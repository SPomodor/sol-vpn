using Sol.Core.Settings;
using Sol.Presentation.Rules;
using System.Collections.ObjectModel;
using Sol.Presentation.Collections;
namespace Sol.Presentation;

// Screen projections and commands. Live adapters are attached at the composition root; demo is explicit.
public sealed partial class ShellViewModel : Observable, IDisposable
{
    private bool _AllowLiveConfiguration = true; public bool AllowLiveConfiguration { get => _AllowLiveConfiguration;set { Set(ref _AllowLiveConfiguration, value);RefreshViews(); } }
    public Command ApplyAutoBestCommand { get; private set; } = null!;
    public Command ApplyTelegramPortCommand { get; private set; } = null!;
    private string _AsterlikeSourceStatus = ""; public string AsterlikeSourceStatus { get => _AsterlikeSourceStatus;set { Set(ref _AsterlikeSourceStatus, value);RefreshViews(); } }
    private string _AutoBestLabel = ""; public string AutoBestLabel { get => _AutoBestLabel;set { Set(ref _AutoBestLabel, value);RefreshViews(); } }
    public Command AutoCheckCommand { get; private set; } = null!;
    private bool _AutoPreferVpn = true; public bool AutoPreferVpn { get => _AutoPreferVpn;set { Set(ref _AutoPreferVpn, value);RefreshViews(); } }
    private bool _AutoRefreshSubscriptions = true; public bool AutoRefreshSubscriptions { get => _AutoRefreshSubscriptions;set { Set(ref _AutoRefreshSubscriptions, value);RefreshViews(); } }
    private string _AutoStatus = ""; public string AutoStatus { get => _AutoStatus;set { Set(ref _AutoStatus, value);RefreshViews(); } }
    private bool _AutoUpdateAsterlikeCatalog = false; public bool AutoUpdateAsterlikeCatalog { get => _AutoUpdateAsterlikeCatalog;set { Set(ref _AutoUpdateAsterlikeCatalog, value);RefreshViews(); } }
    private bool _AutoUpdateFlowsealCatalog = false; public bool AutoUpdateFlowsealCatalog { get => _AutoUpdateFlowsealCatalog;set { Set(ref _AutoUpdateFlowsealCatalog, value);RefreshViews(); } }
    private bool _AutoUpdateNoobCatalog = false; public bool AutoUpdateNoobCatalog { get => _AutoUpdateNoobCatalog;set { Set(ref _AutoUpdateNoobCatalog, value);RefreshViews(); } }
    public Command CaptureCommand { get; private set; } = null!;
    private string? _CatalogSourceProgress = ""; public string? CatalogSourceProgress { get => _CatalogSourceProgress;set { Set(ref _CatalogSourceProgress, value);RefreshViews(); } }
    public Command CheckCommand { get; private set; } = null!;
    public Command CheckTelegramChatCommand { get; private set; } = null!;
    public Command CheckTelegramMediaCommand { get; private set; } = null!;
    public Command ChooseCommand { get; private set; } = null!;
    public Command ClearZapretCatalogCommand { get; private set; } = null!;
    public Command ComponentDiagnosticsCommand { get; private set; } = null!;
    public Command ConnectCommand { get; private set; } = null!;
    public Command ReconnectCommand { get; private set; } = new(_ => { }, () => false);
    public Command CopyTelegramCommand { get; private set; } = null!;
    public Command DeleteSubscriptionCommand { get; private set; } = null!;
    private bool _FastStrategyCheck = true; public bool FastStrategyCheck { get => _FastStrategyCheck;set { Set(ref _FastStrategyCheck, value);RefreshViews(); } }
    public Command FavoriteCommand { get; private set; } = null!;
    public Command FavoriteFilterCommand { get; private set; } = null!;
    public Command FavoriteZapretCommand { get; private set; } = null!;
    private string _FlowsealSourceStatus = ""; public string FlowsealSourceStatus { get => _FlowsealSourceStatus;set { Set(ref _FlowsealSourceStatus, value);RefreshViews(); } }
    public Command GenerateStrategyCommand { get; private set; } = null!;
    private string _Health = ""; public string Health { get => _Health;set { Set(ref _Health, value);RefreshViews(); } }
    private bool _IsAutoRunning = false; public bool IsAutoRunning { get => _IsAutoRunning;set { Set(ref _IsAutoRunning, value);RefreshViews(); } }
    private bool _IsPingingServers = false; public bool IsPingingServers { get => _IsPingingServers;set { Set(ref _IsPingingServers, value);RefreshViews(); } }
    public Command LoadAsterlikeCatalogCommand { get; private set; } = null!;
    public Command LoadFlowsealCatalogCommand { get; private set; } = null!;
    public Command LoadNoobCatalogCommand { get; private set; } = null!;
    private string _Message = ""; public string Message { get => _Message;set { Set(ref _Message, value);RefreshViews(); } }
    private string _NoobSourceStatus = ""; public string NoobSourceStatus { get => _NoobSourceStatus;set { Set(ref _NoobSourceStatus, value);RefreshViews(); } }
    public Command OpenDataCommand { get; private set; } = null!;
    public Command OpenTelegramCommand { get; private set; } = null!;
    private ServerPingMode _PingMode = ServerPingMode.Tcp; public ServerPingMode PingMode { get => _PingMode;set { Set(ref _PingMode, value);RefreshViews(); } }
    private int _PingTimeoutMs = 5000; public int PingTimeoutMs { get => _PingTimeoutMs;set { Set(ref _PingTimeoutMs, value);RefreshViews(); } }
    private string _PingUrl = "https://cp.cloudflare.com/generate_204"; public string PingUrl { get => _PingUrl;set { Set(ref _PingUrl, value);RefreshViews(); } }
    public Command RecoverCommand { get; private set; } = null!;
    public Command RefreshCommand { get; private set; } = null!;
    public Command RestoreZapretCatalogCommand { get; private set; } = null!;
    public Command RoutingCommand { get; private set; } = null!;
    private bool _ScopeBoth = false; public bool ScopeBoth { get => _ScopeBoth;set { Set(ref _ScopeBoth, value);RefreshViews(); } }
    private bool _ScopeDiscord = false; public bool ScopeDiscord { get => _ScopeDiscord;set { Set(ref _ScopeDiscord, value);RefreshViews(); } }
    private bool _ScopeYouTube = false; public bool ScopeYouTube { get => _ScopeYouTube;set { Set(ref _ScopeYouTube, value);RefreshViews(); } }
    private string _Status = ""; public string Status { get => _Status;set { Set(ref _Status, value);RefreshViews(); } }
    public Command StopAutoCommand { get; private set; } = null!;
    private int _SubscriptionRefreshMinutes = 720; public int SubscriptionRefreshMinutes { get => _SubscriptionRefreshMinutes;set { Set(ref _SubscriptionRefreshMinutes, value);RefreshViews(); } }
    private string _TelegramChatResult = ""; public string TelegramChatResult { get => _TelegramChatResult;set { Set(ref _TelegramChatResult, value);RefreshViews(); } }
    private string _TelegramMediaResult = ""; public string TelegramMediaResult { get => _TelegramMediaResult;set { Set(ref _TelegramMediaResult, value);RefreshViews(); } }
    private string _TelegramPortInput = "1443"; public string TelegramPortInput { get => _TelegramPortInput;set { Set(ref _TelegramPortInput, value);RefreshViews(); } }
    private string _TelegramProxySecret = ""; public string TelegramProxySecret { get => _TelegramProxySecret;set { Set(ref _TelegramProxySecret, value);RefreshViews(); } }
    public Command ToggleTelegramCommand { get; private set; } = null!;
    private bool _WarnProxyConflict = true; public bool WarnProxyConflict { get => _WarnProxyConflict;set { Set(ref _WarnProxyConflict, value);RefreshViews(); } }
    public Command ZapretCommand { get; private set; } = null!;
    private bool _ZapretGlobal = false; public bool ZapretGlobal { get => _ZapretGlobal;set { Set(ref _ZapretGlobal, value);RefreshViews(); } }
    private string _ZapretOnlineStatus = ""; public string ZapretOnlineStatus { get => _ZapretOnlineStatus;set { Set(ref _ZapretOnlineStatus, value);RefreshViews(); } }
    public Command ZapretProbeCommand { get; private set; } = null!;
    private string _ZapretProbeResult = ""; public string ZapretProbeResult { get => _ZapretProbeResult;set { Set(ref _ZapretProbeResult, value);RefreshViews(); } }
    private bool _ZapretQuic = true; public bool ZapretQuic { get => _ZapretQuic;set { Set(ref _ZapretQuic, value);RefreshViews(); } }
    private string _ZapretSettingsStatus = ""; public string ZapretSettingsStatus { get => _ZapretSettingsStatus;set { Set(ref _ZapretSettingsStatus, value);RefreshViews(); } }
    private string _ZapretTimestampHint = ""; public string ZapretTimestampHint { get => _ZapretTimestampHint;set { Set(ref _ZapretTimestampHint, value);RefreshViews(); } }
    private bool _ZapretVoice = false; public bool ZapretVoice { get => _ZapretVoice;set { Set(ref _ZapretVoice, value);RefreshViews(); } }
    private readonly bool _demo;
    public bool IsDemo => _demo;
    public ShellViewModel(bool demo = true)
    {
        _demo = demo;
        ApplyAutoBestCommand = new(_ => Notice("Демонстрационное действие: ApplyAutoBest"));
        ApplyTelegramPortCommand = new(_ => Notice("Демонстрационное действие: ApplyTelegramPort"));
        AutoCheckCommand = new(_ => Notice("Демонстрационное действие: AutoCheck"));
        CaptureCommand = new(_ => Notice("Демонстрационное действие: Capture"));
        CheckCommand = new(_ => Notice("Демонстрационное действие: Check"));
        CheckTelegramChatCommand = new(_ => Notice("Демонстрационное действие: CheckTelegramChat"));
        CheckTelegramMediaCommand = new(_ => Notice("Демонстрационное действие: CheckTelegramMedia"));
        ChooseCommand = new(_ => Notice("Демонстрационное действие: Choose"));
        ClearZapretCatalogCommand = new(_ => Notice("Демонстрационное действие: ClearZapretCatalog"));
        ComponentDiagnosticsCommand = new(_ => Notice("Демонстрационное действие: ComponentDiagnostics"));
        ConnectCommand = new(_ => Notice("Демонстрационное действие: Connect"));
        CopyTelegramCommand = new(_ => Notice("Демонстрационное действие: CopyTelegram"));
        DeleteSubscriptionCommand = new(_ => Notice("Демонстрационное действие: DeleteSubscription"));
        FavoriteCommand = new(_ => Notice("Демонстрационное действие: Favorite"));
        FavoriteFilterCommand = new(_ => Notice("Демонстрационное действие: FavoriteFilter"));
        FavoriteZapretCommand = new(_ => Notice("Демонстрационное действие: FavoriteZapret"));
        GenerateStrategyCommand = new(_ => Notice("Демонстрационное действие: GenerateStrategy"));
        LoadAsterlikeCatalogCommand = new(_ => Notice("Демонстрационное действие: LoadAsterlikeCatalog"));
        LoadFlowsealCatalogCommand = new(_ => Notice("Демонстрационное действие: LoadFlowsealCatalog"));
        LoadNoobCatalogCommand = new(_ => Notice("Демонстрационное действие: LoadNoobCatalog"));
        OpenDataCommand = new(_ => Notice("Демонстрационное действие: OpenData"));
        OpenTelegramCommand = new(_ => Notice("Демонстрационное действие: OpenTelegram"));
        RecoverCommand = new(_ => Notice("Демонстрационное действие: Recover"));
        RefreshCommand = new(_ => Notice("Демонстрационное действие: Refresh"));
        RestoreZapretCatalogCommand = new(_ => Notice("Демонстрационное действие: RestoreZapretCatalog"));
        RoutingCommand = new(_ => Notice("Демонстрационное действие: Routing"));
        StopAutoCommand = new(_ => Notice("Демонстрационное действие: StopAuto"));
        ToggleTelegramCommand = new(_ => Notice("Демонстрационное действие: ToggleTelegram"));
        ZapretCommand = new(_ => Notice("Демонстрационное действие: Zapret"));
        ZapretProbeCommand = new(_ => Notice("Демонстрационное действие: ZapretProbe"));
        if (demo) Seed();
        TelegramProxySecret = demo ? "00000000000000000000000000000000" : "";
        Message = "Визуальный проект · демонстрационные данные";
        ServersView = new(Profiles);RulesView = new(Rules);ZapretPresetsView = new(Presets);AutoScoresView = new(Scores);
        ServersView.Filter = item => item is ServerProfile server && (SelectedSubscriptionId == null || server.SubscriptionId == SelectedSubscriptionId) && (!FavoritesOnly || _favorites.Contains(server.Id)) && server.Name.Contains(Search, StringComparison.OrdinalIgnoreCase);
        ServersView.CustomSort = new ServerDisplayComparer(_favorites);
        RulesView.Filter = item => item is RuleRow rule && (rule.Name + rule.MatchSummary).Contains(RuleSearch, StringComparison.OrdinalIgnoreCase);
        ZapretPresetsView.Filter = item => item is ZapretPreset preset && (!ZapretFavoritesOnly || _strategyFavorites.Contains(preset.Id)) && preset.DisplayName.Contains(ZapretSearch, StringComparison.OrdinalIgnoreCase);
        ConnectCommand = new(_ => _ = SimulateConnection());
        ZapretCommand = new(_ => { ZapretEnabled = !ZapretEnabled;Changed(nameof(ZapretRunLabel)); });
        ToggleTelegramCommand = new(_ => { TelegramProxyRunning = !TelegramProxyRunning;Changed(nameof(TelegramProxyStatus)); });
        ChooseCommand = new(value => { if(value is ServerProfile server) Selected = server; });
        CaptureCommand = new(value => { IsTun = value?.ToString() == "tun"; });
        RoutingCommand = new(value => { IsGlobal = value?.ToString() == "global"; });
        FavoriteFilterCommand = new(_ => { FavoritesOnly = !FavoritesOnly; });
        FavoriteCommand = new(value => { if(value is ServerProfile server) { if(!_favorites.Add(server.Id))_favorites.Remove(server.Id);RefreshViews(); } });
        FavoriteZapretCommand = new(value => { if(value is string id) { if(!_strategyFavorites.Add(id))_strategyFavorites.Remove(id);RefreshViews(); } });
        DeleteSubscriptionCommand = new(value => { if(value is SubscriptionInfo sub) { Subscriptions.Remove(sub);foreach(var server in Profiles.Where(server=>server.SubscriptionId==sub.Id).ToArray())Profiles.Remove(server); } });
        AutoCheckCommand = new(_ => _ = SimulateAuto());StopAutoCommand = new(_ => IsAutoRunning = false);
        GenerateStrategyCommand = new(_ => _ = SimulateAuto());ApplyAutoBestCommand = new(_ => SelectedZapretPreset = Presets[1]);
        ClearZapretCatalogCommand = new(_ => { Presets.Clear();_preset=null;_strategyFavorites.Clear();Scores.Clear();_strategyResults=[];AutoBestLabel="";StrategyText="";CanEditStrategyArguments=false;Changed(null); });RestoreZapretCatalogCommand = new(_ => { if(Presets.Count==0)SeedPresets();Changed(null); });
        LoadFlowsealCatalogCommand = new(_ => _ = SimulateSource("flowseal"));LoadAsterlikeCatalogCommand = new(_ => _ = SimulateSource("asterlike"));LoadNoobCatalogCommand = new(_ => _ = SimulateSource("noob"));
        RefreshCommand = new(_ => Notice("Демонстрационные подписки обновлены"));
        RecoverCommand = new(_ => { Connected = ZapretEnabled = TelegramProxyRunning = false;Notice("Демонстрационное состояние сброшено"); });
        CheckCommand = new(_ => Health = "Демонстрация: HTTPS доступен");ComponentDiagnosticsCommand = new(_ => Notice("Демонстрационные сообщения компонентов"));
        ZapretProbeCommand = new(_ => ZapretProbeResult = "Демонстрация: 9 из 9 проверок завершены");
        CheckTelegramChatCommand = new(_ => TelegramChatResult = "Демонстрация: соединение установлено");CheckTelegramMediaCommand = new(_ => TelegramMediaResult = "Демонстрация: медиа доступны");
        Status = "Готов к подключению";Health = "Демонстрационные данные";AutoStatus = "Подбор ещё не запускался";AutoBestLabel = "Лучший вариант ещё не найден";
        ZapretOnlineStatus = "Flowseal: 17 стратегий\nAsterlike: 28 стратегий\nTheFirstNoob: 24 стратегии";
        FlowsealSourceStatus = AsterlikeSourceStatus = NoobSourceStatus = "Сохранённые стратегии доступны офлайн";
        ZapretSettingsStatus = "Параметры сохранены в памяти";ZapretTimestampHint = "Подсказка для выбранной стратегии";ZapretProbeResult = "Проверки ещё не запускались";
        TelegramChatResult = TelegramMediaResult = "Не проверено";
        if (!demo)
        {
            DisableUnavailableComponents();
            ConnectCommand = RefreshCommand = DeleteSubscriptionCommand = ChooseCommand = CaptureCommand = RoutingCommand = FavoriteCommand = FavoriteZapretCommand = new(_ => { }, () => false);
            StrategyText = "";CanEditStrategyArguments = false;Health = "Сервисы не подключены";
            ZapretOnlineStatus = "Каталоги не подключены";ZapretSettingsStatus = "Сервисы не подключены";
            FlowsealSourceStatus = AsterlikeSourceStatus = NoobSourceStatus = "Источник не загружен";
            ZapretTimestampHint = "";AutoBestLabel = "";TelegramChatResult = TelegramMediaResult = "Проверка не запускалась";
            Message = "";
        }
        PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is not (null or nameof(Connected) or nameof(VpnTransition) or nameof(IsAutoRunning) or nameof(ZapretEnabled) or nameof(AllowLiveConfiguration) or nameof(CatalogSourceProgress))) return;
            foreach (var command in new[] { ConnectCommand, ReconnectCommand, ChooseCommand, CaptureCommand, RoutingCommand, RefreshCommand, RefreshSubscriptionCommand, ZapretCommand, AutoCheckCommand, GenerateStrategyCommand,
                ApplyAutoBestCommand, StopAutoCommand, LoadFlowsealCatalogCommand, LoadAsterlikeCatalogCommand, LoadNoobCatalogCommand, ClearZapretCatalogCommand, RestoreZapretCatalogCommand, ZapretProbeCommand }) command.Refresh();
        };
    }
}
