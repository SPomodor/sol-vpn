using Sol.Core.Connections;
using Sol.Core.Profiles;
using Sol.Core.Routing;
using Sol.Core.Diagnostics;

namespace Sol.Presentation;

public sealed partial class ShellViewModel
{
    private ProfileCatalog? _catalog;
    private RuleBook? _ruleBook;
    private IConnectionService? _connection;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly List<Action> _liveCleanup = [];
    private Action<Action> _dispatch = action => action();
    private Action<bool, bool>? _saveModes;
    private int _working;
    private Command? _applyRules;
    private int _rulesVersion;
    private bool _stableVpnConnected;
    private ILatencyProbe? _probe;
    private CancellationTokenSource? _pingCancellation;
    private Action? _startBackground;
    private ITelegramProxy? _telegramService;
    private IGeoDataCatalog? _geo;
    private IDomainDiscovery? _domains;
    public Guid RulesRevision => _ruleBook?.Revision ?? Guid.Empty;
    public bool IsReady => _demo || _catalog is not null;
    public Func<string, Task<bool>>? RequestElevation { get; set; }
    public Action<bool>? RememberVpnState { get; set; }
    public Action<bool>? RememberZapretState { get; set; }
    public Action<bool>? RememberTelegramState { get; set; }
    public Command RefreshSubscriptionCommand { get; private set; } = new(_ => { }, () => false);

    public void AttachLive(ProfileCatalog catalog, RuleBook rules, IConnectionService connection,
        ILatencyProbe probe, Action<Action> dispatch, Action<bool, bool> saveModes,
        Func<Sol.Core.Settings.UserPreferences>? preferences = null, Action<Sol.Core.Settings.UserPreferences>? savePreferences = null,
        Func<Task>? openFolder = null, Action? startBackground = null, ITelegramProxy? telegram = null,
        Func<string, Task>? openUri = null, Action<string>? copyText = null, IGeoDataCatalog? geo = null, IDomainDiscovery? domains = null,
        Sol.Core.Zapret.IZapretService? zapret = null)
    {
        _catalog = catalog;_ruleBook = rules;_connection = connection;_probe = probe;_dispatch = dispatch;_saveModes = saveModes;
        if (preferences is not null) { _selectedSubscriptionId = preferences().SelectedSubscriptionId;_suspendTelegramRules = preferences().SuspendTelegramRules; }
        _startBackground = startBackground;
        _geo = geo;_domains = domains;
        var activeSource = catalog.State.ActiveSubscriptionId();
        void CatalogChanged() => Dispatch(() =>
        {
            SyncCatalog();ReconcileImportedRules();RequestRulesApply();
            var source = catalog.State.ActiveSubscriptionId();
            if (source != activeSource) { activeSource = source;RequestZapretRefresh(); }
        });
        void RulesChanged() => Dispatch(() => { SyncRules();RequestRulesApply(); });
        void ConnectionChanged(ConnectionSnapshot state) => Dispatch(() => SyncConnection(state));
        catalog.Changed += CatalogChanged;rules.Changed += RulesChanged;connection.Changed += ConnectionChanged;
        _liveCleanup.Add(() => { catalog.Changed -= CatalogChanged;rules.Changed -= RulesChanged;connection.Changed -= ConnectionChanged; });
        ConnectCommand = Command.FromAsync(_ => RunLiveAsync(async () =>
        {
            if (Connected)
            {
                try { RememberVpnState?.Invoke(false); }
                finally { await connection.DisconnectAsync(_lifetime.Token); }
            }
            else
            {
                if (IsTun && RequestElevation is not null && await RequestElevation("vpn")) return;
                await SelectVisibleSourceAsync();
                await connection.ConnectAsync(BuildRequest(), ConfirmProxyConflict(), _lifetime.Token);
                RememberVpnState?.Invoke(true);
            }
        }), ReportError, () => !IsBusy);
        ReconnectCommand = Command.FromAsync(_ => RunLiveAsync(async () => { await SelectVisibleSourceAsync();await connection.ReconnectAsync(BuildRequest(), _lifetime.Token); }), ReportError,
            () => Connected && CanConfigure);
        ChooseCommand = Command.FromAsync(value => RunLiveAsync(async () =>
        {
            if (value is not ServerProfile profile) return;
            var previousProfile = catalog.State.SelectedId;var previousGroup = catalog.State.SelectedGroupId;
            await catalog.SelectAsync(profile.Id, _lifetime.Token);
            try { if (Connected) await connection.SwitchAsync(BuildRequest(), _lifetime.Token); }
            catch
            {
                if (previousGroup is not null) await catalog.SelectGroupAsync(previousGroup, _lifetime.Token);
                else if (previousProfile is not null) await catalog.SelectAsync(previousProfile, _lifetime.Token);
                throw;
            }
        }), ReportError, () => CanConfigure);
        FavoriteCommand = Command.FromAsync(value => value is ServerProfile profile ? catalog.ToggleFavoriteAsync(profile.Id, _lifetime.Token) : Task.CompletedTask, ReportError);
        DeleteSubscriptionCommand = Command.FromAsync(value => RunLiveAsync(async () =>
        {
            if (value is not SubscriptionInfo subscription) return;
            if (Connected) await connection.DisconnectAsync(_lifetime.Token);
            await catalog.DeleteAsync(subscription.Id, _lifetime.Token);
            ReconcileImportedRules(fail: true);SyncRules();
            if (SelectedSubscriptionId == subscription.Id) SelectedSubscriptionId = null;
            Notice("Подписка и её правила удалены. Её серверы исключены из групп.");
        }), ReportError, () => IsReady && !IsBusy && !IsAutoRunning);
        RefreshCommand = Command.FromAsync(_ => RunLiveAsync(async () =>
        {
            var count = 0;
            foreach (var subscription in catalog.State.Subscriptions.Where(s => s.Url.Length > 0).ToArray())
            { await catalog.ImportAsync(subscription.Url, subscription.Name, subscription.Id, _lifetime.Token);count++; }
            Notice($"Обновлено подписок: {count}");
        }), ReportError, () => CanConfigure);
        RefreshSubscriptionCommand = Command.FromAsync(value => RunLiveAsync(async () =>
        {
            if (value is not SubscriptionInfo subscription || string.IsNullOrWhiteSpace(subscription.Url)) return;
            await catalog.ImportAsync(subscription.Url, subscription.Name, subscription.Id, _lifetime.Token);
            Notice("Подписка обновлена.");
        }), ReportError, () => CanConfigure);
        CaptureCommand = Command.FromAsync(value => RunLiveAsync(async () =>
        {
            var tun = value?.ToString() == "tun";
            if (tun && Connected && RequestElevation is not null && await RequestElevation("tun")) return;
            var previous = IsTun;
            _saveModes(tun, IsGlobal);
            IsTun = tun;
            try { if (Connected) await connection.SwitchAsync(BuildRequest(), _lifetime.Token); }
            catch
            {
                if (connection.Snapshot.Phase == ConnectionPhase.Connected) { IsTun = previous;_saveModes(previous, IsGlobal); }
                throw;
            }
        }), ReportError, () => CanConfigure);
        RoutingCommand = Command.FromAsync(value => RunLiveAsync(async () =>
        {
            var global = value?.ToString() == "global";
            var previous = IsGlobal;
            _saveModes(IsTun, global);
            IsGlobal = global;
            try { if (Connected) await connection.SwitchAsync(BuildRequest(), _lifetime.Token); }
            catch
            {
                if (connection.Snapshot.Phase == ConnectionPhase.Connected) { IsGlobal = previous;_saveModes(IsTun, previous); }
                throw;
            }
        }), ReportError, () => CanConfigure);
        _applyRules = Command.FromAsync(_ => RunLiveAsync(async () =>
        {
            var applied = -1;
            while (Connected && applied != _rulesVersion)
            {
                applied = _rulesVersion;
                await connection.SwitchAsync(BuildRequest(), _lifetime.Token);
            }
        }), ReportError);
        RecoverCommand = Command.FromAsync(_ => RunLiveAsync(async () =>
        { await connection.RestoreAsync(_lifetime.Token);if (_zapretService is not null) await _zapretService.RecoverAsync();Notice("Восстановление собственных настроек SOL завершено. Чужие изменения сохранены."); }), ReportError, () => !IsBusy && !IsAutoRunning);
        ComponentDiagnosticsCommand = new(_ =>
        {
            foreach (var line in connection.RecentLogs) Events.Insert(0, line);
            Notice(connection.RecentLogs.Count == 0 ? "Журнал ядра пока пуст." : "Добавлены сообщения ядра mihomo.");
        });
        DisableUnavailableComponents();
        if (telegram is not null && preferences is not null && savePreferences is not null)
            AttachTelegram(telegram, preferences, savePreferences, openUri, copyText);
        OpenDataCommand = openFolder is null ? new(_ => { }, () => false) : Command.FromAsync(_ => openFolder(), ReportError);
        if (preferences is not null && savePreferences is not null)
        {
            System.ComponentModel.PropertyChangedEventHandler changed = (_, args) =>
            {
                if (args.PropertyName is not (nameof(AllowLiveConfiguration) or nameof(WarnProxyConflict) or nameof(AutoPreferVpn) or nameof(AutoRefreshSubscriptions) or nameof(SubscriptionRefreshMinutes) or nameof(SelectedSubscriptionId))) return;
                try
                {
                    savePreferences(preferences() with { AllowLiveConfiguration = AllowLiveConfiguration, WarnProxyConflict = WarnProxyConflict,
                        AutoPreferVpn = AutoPreferVpn, AutoRefreshSubscriptions = AutoRefreshSubscriptions, SubscriptionRefreshMinutes = SubscriptionRefreshMinutes,
                        SelectedSubscriptionId = SelectedSubscriptionId ?? "" });
                    if (args.PropertyName is nameof(AutoPreferVpn)) RequestRulesApply();
                }
                catch (Exception failure) { ReportError(failure); }
            };
            PropertyChanged += changed;_liveCleanup.Add(() => PropertyChanged -= changed);
        }
        CheckCommand = Command.FromAsync(async _ =>
        { Health = await probe.CheckHttpsAsync(_lifetime.Token) ? "HTTPS доступен через текущую сетевую конфигурацию" : "Проверка HTTPS не пройдена"; }, ReportError);
        StrategyText = "";FlowsealSourceStatus = AsterlikeSourceStatus = NoobSourceStatus = "Источник не загружен";
        Message = "";Status = "VPN отключён";Health = "mihomo будет запущен при подключении";
        ZapretOnlineStatus = "Каталоги ещё не загружены";ZapretSettingsStatus = "Компонент не настроен";
        AutoStatus = "Подбор не запущен";AutoBestLabel = "";ZapretProbeResult = "Проверки не запускались";
        TelegramChatResult = TelegramMediaResult = "Проверка не запускалась";
        if (zapret is not null && preferences is not null && savePreferences is not null) AttachZapret(zapret, preferences, savePreferences);
        SyncCatalog();ReconcileImportedRules();SyncRules();
        if (connection.Snapshot.Phase != ConnectionPhase.Disconnected) SyncConnection(connection.Snapshot);
        if (_telegramRulesPaused && Connected) RequestRulesApply();
        Changed(null);
    }

    public void SetStartupError(string message) { VpnHasError = true;Notice(message);Status = "Не удалось загрузить данные SOL";Changed(null); }
    private async Task ImportLiveAsync(string input, string name, string? id)
    {
        if (_catalog is null) throw new InvalidOperationException("Каталог не загружен.");
        var before = _catalog.State.Subscriptions.Select(s => s.Id).ToHashSet();
        var count = await _catalog.ImportAsync(input, name, id, _lifetime.Token);
        SyncCatalog();ReconcileImportedRules(fail: true);SyncRules();
        var imported = id ?? _catalog.State.Subscriptions.FirstOrDefault(s => !before.Contains(s.Id))?.Id;
        if (imported is not null) SelectedSubscriptionId = imported;
        Notice(id is null ? $"Импортировано серверов: {count}" : $"Подписка обновлена: {count} серверов");
    }
    private async Task CheckLivePingsAsync(IReadOnlyCollection<string>? ids = null)
    {
        if (_pingCancellation is not null) { _pingCancellation.Cancel();return; }
        if (_probe is null || _catalog is null) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pingCancellation = cancellation;
        IsPingingServers = true;
        try
        {
            var progress = new Progress<ProfileLatency>(result =>
            {
                if (!ReferenceEquals(_pingCancellation, cancellation) || cancellation.IsCancellationRequested || !Profiles.Any(p => p.Id == result.Id)) return;
                _pings[result.Id] = result.Milliseconds is { } value ? value + " мс" : result.Error ?? "—";
                Changed(nameof(ServerPing));
            });
            await _probe.ProbeAsync(_catalog.State.Profiles.Where(p => ids is null || ids.Contains(p.Id)).ToArray(), PingMode, PingUrl, PingTimeoutMs, progress, cancellation.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (!_lifetime.IsCancellationRequested) ReportError(error); }
        finally { _pingCancellation = null;IsPingingServers = false; }
    }
    private void Dispatch(Action action) { if (!_lifetime.IsCancellationRequested) _dispatch(() => { if (!_lifetime.IsCancellationRequested) action(); }); }
    private async Task RunLiveAsync(Func<Task> action)
    {
        _working++;Changed(null);
        try { await action(); }
        finally { _working--;Changed(null); }
    }
    private void ReportError(Exception error)
    {
        var text = error is InvalidOperationException or IOException or ArgumentException ? error.Message : "Операция SOL не выполнена. Проверьте диагностику.";
        VpnHasError = _connection?.Snapshot.Phase == ConnectionPhase.Faulted;
        Notice(text);Changed(null);
    }
    private ConnectionRequest BuildRequest()
    {
        ReconcileImportedRules(fail: true);
        var catalog = _catalog ?? throw new InvalidOperationException("Каталог не загружен.");
        var selected = catalog.State.SelectedId ?? throw new InvalidOperationException("Выберите сервер.");
        var primary = catalog.State.PrimaryGroupId();
        var source = catalog.State.Groups.FirstOrDefault(g => g.Id == primary)?.SubscriptionId ?? catalog.State.Profiles.First(p => p.Id == selected).SubscriptionId;
        var scope = SubscriptionPolicyScope.Create(catalog.State, _ruleBook!.State.Rules, source);
        if (!scope.Profiles.Any(p => p.Id == selected)) selected = scope.Profiles.FirstOrDefault()?.Id ?? throw new InvalidOperationException("В выбранном источнике нет серверов.");
        return new(scope.Profiles, selected, IsTun ? CaptureMode.Tun : CaptureMode.SystemProxy, IsGlobal, AutoPreferVpn,
            ZapretEnabled, EffectiveRules(scope.Rules), _ruleBook.State.DomainSets, scope.Groups, primary, scope.Providers);
    }
    private async Task SelectVisibleSourceAsync()
    {
        if (_catalog is null || SelectedSubscriptionId is null) return;
        var state = _catalog.State;
        var source = state.ActiveSubscriptionId();
        if (source == SelectedSubscriptionId) return;
        var primary = state.Groups.FirstOrDefault(g => g.SubscriptionId == SelectedSubscriptionId && g.Name.Equals("PROXY", StringComparison.OrdinalIgnoreCase));
        if (primary is not null) await _catalog.SelectGroupAsync(primary.Id, _lifetime.Token);
        else if (state.Profiles.FirstOrDefault(p => p.SubscriptionId == SelectedSubscriptionId) is { } profile) await _catalog.SelectAsync(profile.Id, _lifetime.Token);
    }
    private void SyncCatalog()
    {
        if (_catalog is null) return;
        ProxyGroups.ReplaceAll(_catalog.State.Groups);
        Profiles.ReplaceAll(_catalog.State.Profiles.Select(p => new ServerProfile(p.Id, p.SubscriptionId, p.Name)));
        Subscriptions.ReplaceAll(_catalog.State.Subscriptions.Select(s => new SubscriptionInfo(s.Id, s.Name, s.Url, s.UpdatedAt,
            _catalog.State.Profiles.Count(p => p.SubscriptionId == s.Id), s.ExpiresAt is { } expires ? "до " + expires.ToLocalTime().ToString("dd.MM.yyyy") : "Срок не указан")));
        _favorites.Clear();foreach (var id in _catalog.State.Favorites) _favorites.Add(id);
        Selected = Profiles.FirstOrDefault(p => p.Id == _catalog.State.SelectedId);
        EnsureSelectedSubscription();
        SyncRules();RefreshViews();Changed(null);
    }
    private void SyncRules()
    {
        if (_ruleBook is null) return;
        _zapretRuleTargets.Clear();_defaultTargetUsesZapret = false;
        foreach (var rule in EffectiveRules(_ruleBook.State.Rules).Where(r => r.Enabled && r.CombinesZapret))
        {
            if (rule.Action == RouteAction.Group && rule.TargetId is { } target) _zapretRuleTargets.Add(target);
            else if (rule.Action is RouteAction.Proxy or RouteAction.Auto) _defaultTargetUsesZapret = true;
        }
        var previousRows = Rules.ToDictionary(row => row.Id);
        Rules.ReplaceAll(_ruleBook.State.Rules.Where(r => r.SubscriptionId == SelectedSubscriptionId).Select(rule => new Sol.Presentation.Rules.RuleRow
        {
            Id = rule.Id, Name = RuleDisplayValue(rule), MatchSummary = rule.Kind + ", " + RuleDisplayValue(rule) + (rule.SubscriptionId is { } source ? " · Подписка: " + (_catalog?.State.Subscriptions.FirstOrDefault(s => s.Id == source)?.Name ?? source) : ""),
            Direction = (rule.Action == RouteAction.Group ? TargetName(rule.TargetId!) : ActionText(rule.Action)) + (rule.CombinesZapret ? " / ZAPRET" : ""),
            Badge = rule.Kind switch { RouteKind.Domain => "DOMAIN", RouteKind.FullDomain => "FULL", RouteKind.Keyword => "KEYWORD", RouteKind.Ip => "IP", RouteKind.Geosite => "GEOSITE", RouteKind.Geoip => "GEOIP", RouteKind.Process => "PROCESS", RouteKind.Native => rule.Value.Split(',')[0], _ => "НАБОР" },
            Enabled = rule.Enabled,
            TemporarilyDisabled = TelegramRulePaused(rule),
            UseZapret = rule.CombinesZapret,
            Toggle = new Command(_ => SafeRuleChange(() => _ruleBook.Toggle(rule.Id))),
            Delete = new Command(_ => SafeRuleChange(() => _ruleBook.Delete(rule.Id))),
            MoveUp = new Command(_ => MoveCoreRule(rule.Id, -1)), MoveDown = new Command(_ => MoveCoreRule(rule.Id, 1))
        }).Select(row => previousRows.TryGetValue(row.Id, out var previous) &&
            previous.Name == row.Name && previous.MatchSummary == row.MatchSummary && previous.Direction == row.Direction &&
            previous.Badge == row.Badge && previous.Enabled == row.Enabled && previous.UseZapret == row.UseZapret &&
            previous.TemporarilyDisabled == row.TemporarilyDisabled ? previous : row));
        DomainSets.ReplaceAll(_ruleBook.State.DomainSets.Select(set => new CustomDomainSet(set.Name, set.Domains)));
        Changed(null);
    }
    private void SafeRuleChange(Action action) { try { action(); } catch (Exception error) { ReportError(error); } }
    private void MoveCoreRule(string id, int offset)
    {
        var rules = _ruleBook!.State.Rules.Where(r => r.SubscriptionId == SelectedSubscriptionId).ToArray();
        var index = Array.FindIndex(rules, r => r.Id == id);
        if (index < 0) return;
        SafeRuleChange(() => _ruleBook.Move(id, rules[Math.Clamp(index + offset, 0, rules.Length - 1)].Id, offset > 0));
    }
    private void SyncConnection(ConnectionSnapshot state)
    {
        if (state.Phase == ConnectionPhase.Connected)
        {
            if (state.Capture is CaptureMode.Tun or CaptureMode.SystemProxy) IsTun = state.Capture == CaptureMode.Tun;
            if (state.Global is { } global) IsGlobal = global;
        }
        _proxyRuntimeRevision++;
        // A previous core's health/selection is never presented as current after a transition.
        if (state.Phase != ConnectionPhase.Connected) { _proxyRuntime.Clear();ProxyRuntimeStatus = ""; }
        Connected = state.Phase == ConnectionPhase.Connected;
        VpnTransition = state.Phase is ConnectionPhase.Connecting or ConnectionPhase.Disconnecting;
        VpnHasError = state.Phase == ConnectionPhase.Faulted;
        Status = VpnStateTitle;
        Health = Connected ? "Ядро готово · доступность сервера проверяется отдельно" : "Сетевой захват SOL отключён";
        if (!state.StateKnown) { Status = "Нет связи со службой SOL";Health = "Состояние сетевого захвата неизвестно. Движки могут продолжать работать."; }
        if (state.Error is { } error) Notice(error);
        if (state.Phase is ConnectionPhase.Connected or ConnectionPhase.Disconnected or ConnectionPhase.Faulted)
        {
            var previous = _stableVpnConnected;_stableVpnConnected = Connected;
            if (previous != _stableVpnConnected && ZapretEnabled) RequestZapretRefresh();
        }
        Changed(null);
    }
    private void DisableUnavailableComponents()
    {
        var unavailable = new Command(_ => { }, () => false);
        ZapretCommand = ToggleTelegramCommand = AutoCheckCommand = GenerateStrategyCommand = ApplyAutoBestCommand = StopAutoCommand =
            LoadFlowsealCatalogCommand = LoadAsterlikeCatalogCommand = LoadNoobCatalogCommand = ClearZapretCatalogCommand = RestoreZapretCatalogCommand =
            CheckTelegramChatCommand = CheckTelegramMediaCommand = ZapretProbeCommand = CheckCommand = ApplyTelegramPortCommand = CopyTelegramCommand = OpenTelegramCommand = unavailable;
    }
    private void RequestRulesApply() { _rulesVersion++;_applyRules?.Execute(null); }
    public void ReportOperationError(Exception error) => ReportError(error);
    private static string ActionText(RouteAction action) => action switch { RouteAction.Proxy or RouteAction.Auto => "PROXY", RouteAction.Direct => "DIRECT", RouteAction.Zapret => "ZAPRET", _ => "BLOCK" };
    private static RouteKind CoreKind(RuleValueKind kind) => kind switch
    { RuleValueKind.Domain => RouteKind.Domain, RuleValueKind.FullDomain => RouteKind.FullDomain, RuleValueKind.Keyword => RouteKind.Keyword,
        RuleValueKind.Ip => RouteKind.Ip, RuleValueKind.Geosite => RouteKind.Geosite, RuleValueKind.Geoip => RouteKind.Geoip,
        RuleValueKind.Process => RouteKind.Process, _ => RouteKind.CustomSet };
    private static RouteAction CoreAction(string action) => action.StartsWith("group:", StringComparison.Ordinal) ? RouteAction.Group : action switch { "vpn" => RouteAction.Proxy, "direct" => RouteAction.Direct, "zapret" => RouteAction.Zapret, "vpn-zapret" => RouteAction.Auto, "block" => RouteAction.Reject, _ => throw new InvalidOperationException("Неизвестное действие правила.") };
    private static string LegacyAction(RouteAction action) => action switch { RouteAction.Proxy => "vpn", RouteAction.Direct => "direct", RouteAction.Zapret => "zapret", RouteAction.Auto => "vpn-zapret", _ => "block" };
    private SiteRule? EditableCoreRule(string id)
    {
        var rule = _ruleBook!.State.Rules.FirstOrDefault(r => r.Id == id);
        if (rule is null) return null;
        var prefix = rule.Kind switch { RouteKind.Domain => "domain:", RouteKind.FullDomain => "full:", RouteKind.Keyword => "keyword:", RouteKind.Ip => "ip:",
            RouteKind.Geosite => "geosite:", RouteKind.Geoip => "geoip:", RouteKind.Process => "process:", _ => "sol-set:" };
        return new(rule.Id, rule.Value, [prefix + rule.Value], rule.Action == RouteAction.Group ? "group:" + rule.TargetId : rule.Action == RouteAction.Auto ? "vpn" : LegacyAction(rule.Action), rule.Enabled,
            _catalog?.State.ImportedRules.Any(r => r.Id == rule.Id) == true ? RuleOrigin.Subscription : RuleOrigin.User, UseZapret: rule.CombinesZapret, SubscriptionId: rule.SubscriptionId);
    }
}
