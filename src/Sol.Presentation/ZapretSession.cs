using Sol.Core.Settings;
using Sol.Core.Zapret;
using Sol.Core.Profiles;

namespace Sol.Presentation;

public sealed partial class ShellViewModel
{
    private IZapretService? _zapretService;
    private CancellationTokenSource? _autoCancellation;
    private Command? _refreshZapret;
    private int _zapretRevision;
    private bool _syncZapret;
    private Action<string>? _persistZapretSelection;
    private StrategyResult[] _strategyResults = [];
    public bool CanEditStrategyArguments { get; private set; } = true;
    private void AttachZapret(IZapretService service, Func<UserPreferences> preferences, Action<UserPreferences> save)
    {
        _zapretService = service;
        var saved = preferences();
        ZapretQuic = saved.ZapretQuic;ZapretVoice = saved.ZapretVoice;ZapretGlobal = saved.ZapretGlobal;
        AutoUpdateFlowsealCatalog = saved.AutoUpdateFlowsealCatalog;AutoUpdateAsterlikeCatalog = saved.AutoUpdateAsterlikeCatalog;AutoUpdateNoobCatalog = saved.AutoUpdateNoobCatalog;
        FastStrategyCheck = saved.FastStrategyCheck;
        ScopeBoth = saved.StrategyScope == 0;ScopeYouTube = saved.StrategyScope == 1;ScopeDiscord = saved.StrategyScope == 2;
        _strategyFavorites.Clear();foreach (var id in saved.ZapretFavorites.Split('\n', StringSplitOptions.RemoveEmptyEntries)) _strategyFavorites.Add(id);
        RefreshPresets(saved.ZapretPresetId);
        _persistZapretSelection = id => save(preferences() with { ZapretPresetId = id });

        _refreshZapret = Command.FromAsync(async _ =>
        {
            var applied = -1;
            while (applied != _zapretRevision && ZapretEnabled && !IsAutoRunning)
            {
                applied = _zapretRevision;
                await service.StartAsync(BuildZapretRequest(), _lifetime.Token);
            }
        }, ReportError);
        ZapretCommand = Command.FromAsync(_ => RunLiveAsync(async () =>
        {
            if (service.Snapshot.Running) { try { RememberZapretState?.Invoke(false); } finally { await service.StopAsync(); } }
            else
            {
                if (RequestElevation is not null && await RequestElevation("zapret")) return;
                await service.StartAsync(BuildZapretRequest(), _lifetime.Token);
                RememberZapretState?.Invoke(true);
            }
        }), ReportError, () => !IsBusy && !IsAutoRunning && (service.Snapshot.Running || Presets.Count > 0));
        FavoriteZapretCommand = Command.FromAsync(value =>
        {
            if (value is not string id) return Task.CompletedTask;
            var favorites = new HashSet<string>(_strategyFavorites);
            if (!favorites.Add(id)) favorites.Remove(id);
            save(preferences() with { ZapretFavorites = string.Join('\n', favorites.Order(StringComparer.Ordinal)) });
            _strategyFavorites.Clear();foreach (var favorite in favorites) _strategyFavorites.Add(favorite);
            RefreshViews();return Task.CompletedTask;
        }, ReportError);
        void StateChanged(ZapretSnapshot state) => Dispatch(() =>
        {
            var previous = ZapretEnabled;ZapretEnabled = state.Running;
            if (state.Error is { } error) Notice(error);
            if (previous != ZapretEnabled && Connected) RequestRulesApply();
            Changed(null);
        });
        void Log(string text) => Dispatch(() => AppendEvent(text));
        service.Changed += StateChanged;service.Log += Log;
        void CatalogChanged() => Dispatch(() => RefreshPresets());
        service.CatalogChanged += CatalogChanged;
        _liveCleanup.Add(() => { service.Changed -= StateChanged;service.Log -= Log;service.CatalogChanged -= CatalogChanged; });
        LoadFlowsealCatalogCommand = CatalogCommand("flowseal");LoadAsterlikeCatalogCommand = CatalogCommand("asterlike");LoadNoobCatalogCommand = CatalogCommand("noob");
        ClearZapretCatalogCommand = Command.FromAsync(_ => RunLiveAsync(async () =>
        {
            save(preferences() with { AutoUpdateFlowsealCatalog = false, AutoUpdateAsterlikeCatalog = false, AutoUpdateNoobCatalog = false, ZapretFavorites = "", ZapretPresetId = "none", ZapretWasRunning = false });
            _syncZapret = true;
            try { AutoUpdateFlowsealCatalog = AutoUpdateAsterlikeCatalog = AutoUpdateNoobCatalog = false; }
            finally { _syncZapret = false; }
            if (service.Snapshot.Running) await service.StopAsync();
            _strategyFavorites.Clear();_strategyResults = [];Scores.Clear();AutoBestLabel = "";AutoStatus = "Стратегии очищены";ZapretProbeRows.Clear();ZapretProbeResult = "Проверки не запускались";
            await service.ClearAllStrategiesAsync(_lifetime.Token);
            RefreshPresets("none");
            FlowsealSourceStatus = AsterlikeSourceStatus = NoobSourceStatus = "Каталог очищен";
            Notice("Все стратегии очищены, включая локальные и созданные вручную. Автообновление каталогов выключено.");
        }), ReportError, () => !IsBusy && !IsAutoRunning && CatalogSourceProgress is null);
        RestoreZapretCatalogCommand = Command.FromAsync(_ =>
        { service.RestoreBundledStrategies();RefreshPresets();Notice("Встроенные стратегии восстановлены. Удалённые пользовательские стратегии не возвращаются.");return Task.CompletedTask; }, ReportError,
            () => !IsBusy && !IsAutoRunning && CatalogSourceProgress is null);
        ZapretProbeCommand = Command.FromAsync(async _ =>
        {
            ZapretProbeResult = "Проверяем TLS и HTTPS…";ZapretProbeRows.Clear();
            var results = await service.ProbeAsync(CurrentProbeScope, FastStrategyCheck, new Progress<HostProbeResult>(AddProbeRow), _lifetime.Token);
            ZapretProbeResult = $"HTTPS: {results.Count(row => row.Https.Passed)}/{results.Length}. Это проверка ответов, не скорости видео или звонков.";
            foreach (var result in results)
                AppendEvent($"{DateTime.Now:HH:mm:ss}  zapret2 · проверка {result.Domain}: TLS 1.2 {result.Tls12.Label}; TLS 1.3 {result.Tls13.Label}; HTTPS {result.Https.Label} · {result.Https.Detail}");
            AppendEvent($"{DateTime.Now:HH:mm:ss}  zapret2 · {ZapretProbeResult}");
        }, ReportError, () => !IsAutoRunning);
        StopAutoCommand = new(_ => _autoCancellation?.Cancel(), () => IsAutoRunning);
        AutoCheckCommand = Command.FromAsync(_ => RunAutoCheckAsync(), ReportError, () => !IsAutoRunning && !IsBusy && Presets.Count > 0);
        ApplyAutoBestCommand = Command.FromAsync(_ =>
        {
            var best = _strategyResults.Where(r => r.Error is null && r.Pages > 0).OrderByDescending(r => r.Weighted).ThenByDescending(r => r.Pages).FirstOrDefault()
                ?? throw new InvalidOperationException("Нет стратегии с успешной проверкой HTTPS.");
            SelectedZapretPreset = Presets.First(p => p.Id == best.Id);return Task.CompletedTask;
        }, ReportError, () => !IsAutoRunning && _strategyResults.Any(r => r.Error is null && r.Pages > 0));
        GenerateStrategyCommand = Command.FromAsync(_ =>
        {
            double Ratio(StrategyResult score, bool discord)
            {
                var hosts = score.Hosts.Where(h => (h.Domain.Contains("discord", StringComparison.OrdinalIgnoreCase) || h.Domain == "challenges.cloudflare.com") == discord).ToArray();
                return hosts.Sum(h => h.Weighted) / (double)Math.Max(1, hosts.Sum(h => h.Maximum));
            }
            var valid = _strategyResults.Where(score => score.Error is null && score.Pages > 0 && service.CanCompose(score.Id)).ToArray();
            var discord = valid.OrderByDescending(s => Ratio(s, true)).FirstOrDefault();
            var youtube = valid.OrderByDescending(s => Ratio(s, false)).FirstOrDefault();
            if (discord is null || youtube is null || Ratio(discord, true) <= 0 || Ratio(youtube, false) <= 0)
                throw new InvalidOperationException("Сначала выполните подбор для YouTube и Discord.");
            var id = service.Compose(discord.Id, youtube.Id);RefreshPresets(id);
            Notice("Комбо сохранено. Проверьте его целиком перед использованием.");return Task.CompletedTask;
        }, ReportError, () => !IsAutoRunning && _strategyResults.Length > 0);

        System.ComponentModel.PropertyChangedEventHandler changed = (_, args) =>
        {
            if (_syncZapret) return;
            var affectsEngine = args.PropertyName is nameof(SelectedZapretPreset) or nameof(ZapretQuic) or nameof(ZapretVoice) or nameof(ZapretGlobal) or nameof(AutoPreferVpn) or nameof(MergeSubscriptions);
            if (!affectsEngine && args.PropertyName is not (nameof(AutoUpdateFlowsealCatalog) or nameof(AutoUpdateAsterlikeCatalog) or nameof(AutoUpdateNoobCatalog) or nameof(FastStrategyCheck) or nameof(ScopeBoth) or nameof(ScopeYouTube) or nameof(ScopeDiscord))) return;
            try
            {
                save(preferences() with { ZapretPresetId = SelectedZapretPreset.Id, ZapretQuic = ZapretQuic, ZapretVoice = ZapretVoice, ZapretGlobal = ZapretGlobal,
                    AutoUpdateFlowsealCatalog = AutoUpdateFlowsealCatalog, AutoUpdateAsterlikeCatalog = AutoUpdateAsterlikeCatalog, AutoUpdateNoobCatalog = AutoUpdateNoobCatalog,
                    FastStrategyCheck = FastStrategyCheck, StrategyScope = ScopeBoth ? 0 : ScopeYouTube ? 1 : 2 });
                if (args.PropertyName == nameof(SelectedZapretPreset)) UpdateStrategyText();
                if (affectsEngine) RequestZapretRefresh();
            }
            catch (Exception error) { ReportError(error); }
        };
        PropertyChanged += changed;_liveCleanup.Add(() => PropertyChanged -= changed);
        void RulesChanged() => Dispatch(RequestZapretRefresh);
        _ruleBook!.Changed += RulesChanged;_liveCleanup.Add(() => _ruleBook.Changed -= RulesChanged);
        if (service.Snapshot.Running) RememberZapretState?.Invoke(true);
        StateChanged(service.Snapshot);
        CatalogSourceProgress = null;
        ZapretSettingsStatus = "Параметры сохранены на устройстве";
        FlowsealSourceStatus = AsterlikeSourceStatus = NoobSourceStatus = "Встроенные и сохранённые стратегии доступны офлайн";

        Command CatalogCommand(string source) => Command.FromAsync(async _ =>
        {
            if (CatalogSourceProgress is not null) throw new InvalidOperationException("Дождитесь загрузки другого источника.");
            CatalogSourceProgress = source;
            try
            {
                var result = await service.UpdateCatalogAsync(source, _lifetime.Token);
                var text = $"Принято: {result.Accepted}, новых: {result.Added}, пропущено: {result.Skipped} · {result.Commit[..7]}";
                if (source == "flowseal") FlowsealSourceStatus = text;else if (source == "asterlike") AsterlikeSourceStatus = text;else NoobSourceStatus = text;
                ZapretOnlineStatus = source + ": " + text;RefreshPresets();
                AppendEvent($"{DateTime.Now:HH:mm:ss}  zapret2 · каталог {source}: {text}");
            }
            finally { CatalogSourceProgress = null; }
        }, ReportError, () => !ZapretEnabled && !IsAutoRunning);
    }
    private ProbeScope CurrentProbeScope => ScopeBoth ? ProbeScope.Both : ScopeYouTube ? ProbeScope.YouTube : ProbeScope.Discord;
    private ZapretRequest BuildZapretRequest()
    {
        var state = _catalog!.State;
        var source = state.ActiveSubscriptionId() ?? "";
        var rules = SubscriptionPolicyScope.Create(state, _ruleBook!.State.Rules, MergeSubscriptions, source).Rules;
        return new(new(SelectedZapretPreset.Id, ZapretQuic, ZapretVoice, ZapretGlobal, AutoPreferVpn: AutoPreferVpn), _stableVpnConnected, EffectiveRules(rules), _ruleBook.State.DomainSets);
    }
    private void RequestZapretRefresh() { _zapretRevision++;if (ZapretEnabled && !IsAutoRunning) _refreshZapret?.Execute(null); }
    private void RefreshPresets(string? selected = null)
    {
        var id = selected ?? SelectedZapretPreset.Id;
        _syncZapret = true;
        try
        {
            Presets.ReplaceAll(_zapretService!.Presets.Select(p => new ZapretPreset(p.Id, p.DisplayName, p.Source, p.Description)));
            SelectedZapretPreset = Presets.FirstOrDefault(p => p.Id == id) ?? Presets.FirstOrDefault() ?? new("none", "Стратегия не выбрана", "");
            UpdateStrategyText();ZapretOnlineStatus = $"Доступно стратегий: {Presets.Count}";
        }
        finally { _syncZapret = false; }
        _persistZapretSelection?.Invoke(SelectedZapretPreset.Id);
        Changed(null);
    }
    private void UpdateStrategyText()
    {
        if (Presets.Count == 0) { StrategyText = "";CanEditStrategyArguments = false;ZapretTimestampHint = "Стратегия не выбрана.";Changed(nameof(CanEditStrategyArguments));return; }
        var timestamps = _zapretService!.Presets.FirstOrDefault(p => p.Id == SelectedZapretPreset.Id)?.RequiresTcpTimestamps == true;
        ZapretTimestampHint = timestamps ? "На время работы стратегии SOL включает TCP timestamps и сохраняет исходное состояние для восстановления." : "Стратегия не требует изменения TCP timestamps.";
        try { StrategyText = string.Join('\n', _zapretService!.GetArguments(SelectedZapretPreset.Id));CanEditStrategyArguments = true; }
        catch (InvalidOperationException) { StrategyText = "Аргументы встроенной стратегии формируются ядром.";CanEditStrategyArguments = false; }
        Changed(nameof(CanEditStrategyArguments));
    }
    private void SaveLiveStrategy(string text)
    {
        var id = _zapretService!.SaveArguments(SelectedZapretPreset.Id, text);RefreshPresets(id);RequestZapretRefresh();
        Notice("Параметры сохранены отдельной стратегией.");
    }
    private async Task RunAutoCheckAsync()
    {
        if (Connected) throw new InvalidOperationException("Для достоверного подбора отключите VPN SOL: проверка должна идти напрямую.");
        if (RequestElevation is not null && await RequestElevation("auto-check")) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);_autoCancellation = cancellation;
        IsAutoRunning = true;Scores.Clear();_strategyResults = [];ZapretProbeRows.Clear();Changed(null);AutoReviewRequested?.Invoke();
        try
        {
            var candidates = Presets.Where(p => !ZapretFavoritesOnly || _strategyFavorites.Contains(p.Id)).Select(p => p.Id).ToArray();
            _strategyResults = await _zapretService!.AutoCheckAsync(candidates, BuildZapretRequest(), CurrentProbeScope, FastStrategyCheck,
                text => Dispatch(() => AutoStatus = text), result => Dispatch(() =>
                {
                    Scores.Add(new(result.Id, result.Name, result.Summary));
                    if (result.Id != "baseline") _strategyResults = _strategyResults.Append(result).ToArray();
                    ZapretProbeRows.Clear();foreach (var row in result.Hosts) AddProbeRow(row);
                }), cancellation.Token);
            var best = _strategyResults.Where(r => r.Error is null && r.Pages > 0).OrderByDescending(r => r.Weighted).FirstOrDefault();
            AutoBestLabel = best is null ? "Нет успешной стратегии" : "Лучший результат: " + best.Name;
            AutoStatus = "Подбор завершён. Исходное состояние восстановлено.";
        }
        catch (OperationCanceledException) { AutoStatus = "Подбор остановлен. Исходное состояние восстановлено."; }
        finally { IsAutoRunning = false;_autoCancellation = null;Changed(null); }
    }
    private void AddProbeRow(HostProbeResult result)
    {
        ZapretProbeRows.Add(new(result.Domain, result.Tls12.Label, result.Tls13.Label, result.Https.Label + " · " + result.Https.Detail));
    }
    private void AppendEvent(string text)
    {
        Events.Insert(0, text);while (Events.Count > 1000) Events.RemoveAt(Events.Count - 1);
    }
}
