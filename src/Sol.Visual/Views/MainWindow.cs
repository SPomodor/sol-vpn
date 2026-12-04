using static Sol.Visual.Shared.UiElements;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Sol.Presentation;
using Windows.Graphics;

namespace Sol.Visual;

public sealed partial class MainWindow : Window
{
    public ShellViewModel Model { get; }
    private readonly Infrastructure.FoundationRuntime _foundation;
    private readonly Grid _root = new();
    private readonly NavigationView _navigation = new();
    private readonly ContentControl _pageHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly List<Action> _pageCleanup = [];
    private readonly Dictionary<string, NavigationViewItem> _items = [];
    private readonly bool _preview;
    private bool _exiting;
    private readonly CancellationTokenSource _startupRestoreStop = new();
    private TrayIcon? _tray;
    private string _currentPage = "";
    private string _serversTab = "Серверы", _dpiTab = "Стратегии", _domainsTab = "GEOSITE / GEOIP";

    public MainWindow(bool preview)
    {
        _preview = false;
        Title = "SOL";
        AppBrand.Apply(this);
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(1160, 840));
        var startupArgs = Environment.GetCommandLineArgs();
        var liveCapture = startupArgs.FirstOrDefault(arg => arg.StartsWith("--capture-live="))?[15..];
        var agentCapture = startupArgs.FirstOrDefault(arg => arg.StartsWith("--capture-agent-status="))?[23..];
        var demo = preview || startupArgs.Contains("--demo") || startupArgs.Any(arg =>
            arg.StartsWith("--capture=") || arg.StartsWith("--capture-headers=") || arg.StartsWith("--state=") || arg.StartsWith("--dialog="));
        var isolatedCapture = liveCapture ?? agentCapture;
        _foundation = new Infrastructure.FoundationRuntime(demo, isolatedCapture is null ? null : Path.Combine(Path.GetFullPath(isolatedCapture), "data", Guid.NewGuid().ToString("N")), useAgent: agentCapture is not null);
        _interfaceStartup = new(isolatedCapture is null ? null : Path.Combine(_foundation.DataDirectory, "startup"));
        Model = new ShellViewModel(demo);
        var preferences = _foundation.Model.Preferences;
        Model.SuspendTelegramRules = preferences.SuspendTelegramRules;
        Model.RememberZapretState = running =>
        {
            var current = _foundation.Model.Preferences;
            if (current.ZapretWasRunning != running) _foundation.Model.SavePreferences(current with { ZapretWasRunning = running });
        };
        Model.RememberTelegramState = running =>
        {
            var current = _foundation.Model.Preferences;
            if (current.TelegramWasRunning != running) _foundation.Model.SavePreferences(current with { TelegramWasRunning = running });
        };
        Model.RememberVpnState = connected =>
        {
            var current = _foundation.Model.Preferences;
            if (current.VpnWasConnected != connected) _foundation.Model.SavePreferences(current with { VpnWasConnected = connected });
        };
        Model.PingMode = preferences.PingMode;
        Model.PingUrl = preferences.PingUrl;
        Model.PingTimeoutMs = preferences.PingTimeoutMs;
        Model.IsTun = preferences.UseTun;
        Model.IsGlobal = preferences.GlobalRouting;
        Model.AllowLiveConfiguration = preferences.AllowLiveConfiguration;
        Model.WarnProxyConflict = preferences.WarnProxyConflict;
        Model.AutoPreferVpn = preferences.AutoPreferVpn;
        Model.AutoRefreshSubscriptions = preferences.AutoRefreshSubscriptions;
        Model.SubscriptionRefreshMinutes = preferences.SubscriptionRefreshMinutes;
        if (_foundation.Live is { } live)
        {
            Model.AttachLive(live.Profiles, live.Routing, live.Connection, live.Probe, action => DispatcherQueue.TryEnqueue(() => action()),
                (tun, global) => _foundation.Model.SavePreferences(_foundation.Model.Preferences with { UseTun = tun, GlobalRouting = global }),
                () => _foundation.Model.Preferences, value => _foundation.Model.SavePreferences(value),
                async () => { await Windows.System.Launcher.LaunchFolderPathAsync(_foundation.DataDirectory); }, live.StartBackground,
                telegram: live.Telegram, openUri: Sol.Infrastructure.Windows.ApplicationLauncher.OpenTelegramAsync,
                copyText: value => Infrastructure.Clipboard.SetText(value), geo: live.Geo, domains: live.Domains, zapret: live.Zapret);
            Model.RequestElevation = RequestElevationAsync;
            live.Notice += text => DispatcherQueue.TryEnqueue(() => Model.Notice(text));
            if (live.StartupNotice is { } notice) Model.Notice(notice);
        }
        if (_foundation.StartupError is { } startupError) Model.SetStartupError(startupError);
        Model.ConfigureDiagnostics(value => Infrastructure.Clipboard.SetText(value), () => _foundation.Model.Preferences,
            () => $"Управление: {_foundation.Live?.AgentStatus}\nAPI mihomo: {_foundation.Model.EngineStatus}\nХранилище: {_foundation.Model.StorageStatus}\nСохранение доступно: {_foundation.Model.CanSave}\nПрава администратора интерфейса: {Sol.Infrastructure.Windows.ApplicationLauncher.IsElevated()}\nОшибка запуска: {_foundation.StartupError ?? "нет"}\nЖурнал службы:\n{string.Join('\n', _foundation.Live?.AgentLogs ?? [])}");
        _root.RequestedTheme = LoadTheme();
        if (Enum.TryParse<ElementTheme>(Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--theme="))?[8..], true, out var previewTheme)) _root.RequestedTheme = previewTheme;
        Content = _root;
        _root.ActualThemeChanged += (_, _) => ApplyTitleBarTheme(this, _root.ActualTheme);
        ApplyTitleBarTheme(this, _root.ActualTheme);
        _pageHost.Style = Style("PageSurface");
        _navigation.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
        _navigation.IsSettingsVisible = false;
        _navigation.PaneDisplayMode = NavigationViewPaneDisplayMode.Auto;
        _navigation.OpenPaneLength = 232;
        _navigation.CompactModeThresholdWidth = 640;
        _navigation.ExpandedModeThresholdWidth = 960;
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new(16, 8, 0, 16) };
        brand.Children.Add(AppBrand.Mark(30));
        brand.Children.Add(new TextBlock { Text = "SOL", FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _navigation.PaneHeader = brand;
        AddNavigation("home", "Подключение", "\uE83D");
        AddNavigation("servers", "Серверы", "\uE968");
        AddNavigation("rules", "Правила", "\uE8AB");
        AddNavigation("zapret", "Обход DPI", "\uE700");
        AddNavigation("telegram", "Telegram", "\uE724");
        AddNavigation("domains", "Домены и наборы", "\uE8FD");
        AddNavigation("diagnostics", "Диагностика", "\uE9D9", true);
        AddNavigation("settings", "Настройки", "\uE713", true);
        _navigation.Content = _pageHost;_root.Children.Add(_navigation);
        _navigation.ItemInvoked += (_, e) =>
        {
            if (e.InvokedItemContainer.Tag is string key) Model.Page = key;
        };
        Model.PropertyChanged += ModelChanged;
        Closed += (_, _) => { _exiting = true;_startupRestoreStop.Cancel();_startupRestoreStop.Dispose(); };
        Model.AutoReviewRequested += ShowAutoReview;
        // The shared connection method has a synchronous confirmation hook. Prompt
        // before executing it, then grant approval only for that one invocation.
        Closed += (_, _) => { _rulesYamlWindow?.ForceClose();foreach (var cleanup in _pageCleanup) cleanup();_pageCleanup.Clear();_tray?.Dispose();Model.PropertyChanged -= ModelChanged;Model.AutoReviewRequested -= ShowAutoReview;Model.Dispose();_foundation.Dispose(); };
        if (!preview)
        {
            try
            {
                _tray = new TrayIcon(this, () => DispatcherQueue.TryEnqueue(ShowWindow), () => DispatcherQueue.TryEnqueue(async () => await ExitAsync()), () => [Model.VpnStateTitle, Model.ZapretRunLabel, Model.TelegramProxyRunning ? "Telegram: включён" : "Telegram: выключен"]);
            }
            catch (InvalidOperationException error)
            {
                App.WriteError(error);
                Model.Notice("Системный трей недоступен. SOL открыт в окне. " + error.Message);
            }
        }
        AppWindow.Closing += (_, args) =>
        {
            if (_exiting || _tray == null) return;
            args.Cancel = true;
            AppWindow.Hide();
        };
        var args = Environment.GetCommandLineArgs();
        var page = args.FirstOrDefault(a => a.StartsWith("--page="))?[7..] ?? "home";
        if (!_items.ContainsKey(page)) page = "home";
        var tab = args.FirstOrDefault(a=>a.StartsWith("--tab="))?[6..];
        if(tab != null) { if(page=="servers")_serversTab=tab;else if(page=="zapret")_dpiTab=tab;else if(page=="domains")_domainsTab=tab; }
        if (demo) Model.ApplyDisplayState(args.FirstOrDefault(a=>a.StartsWith("--state="))?[8..] ?? "default");
        Model.Page = page;Navigate(page);
        _root.Loaded += async (_, _) =>
        {
            if (liveCapture is not null) { await CaptureLiveAsync(Path.GetFullPath(liveCapture));return; }
            if (agentCapture is not null) { await CaptureAgentStatusAsync(Path.GetFullPath(agentCapture));return; }
            var headerCapture = args.FirstOrDefault(a => a.StartsWith("--capture-headers="))?[18..];
            if (headerCapture != null) { await CaptureCompactHeadersAsync(Path.GetFullPath(headerCapture));return; }
            var capture = args.FirstOrDefault(a => a.StartsWith("--capture="))?[10..];
            if (capture != null) { await CapturePreviewAsync(Path.GetFullPath(capture));return; }
            if (!demo)
            {
                try
                {
                    if (_foundation.Live?.UsesAgent == true && Sol.Infrastructure.Agent.AgentInstallation.PackageNeedsUpdate(AppContext.BaseDirectory))
                        Model.Notice("Доступна новая сборка службы SOL Agent. Обновите службу в настройках: исправления ядра применяются только после обновления агента.");
                    if (_foundation.Model.CanSave && _foundation.Model.IsFirstRun)
                    {
                        var alreadyEnabled = _interfaceStartup.Enabled;
                        _interfaceStartup.Configure(true, Environment.ProcessPath!, _foundation.Model.Preferences.StartInterfaceInTray);
                        try { _foundation.Model.SavePreferences(_foundation.Model.Preferences); }
                        catch { if (!alreadyEnabled) _interfaceStartup.Configure(false, Environment.ProcessPath!, false);throw; }
                    }
                    else if (_interfaceStartup.Enabled) _interfaceStartup.Configure(true, Environment.ProcessPath!, _foundation.Model.Preferences.StartInterfaceInTray);
                }
                catch (Exception error) { Model.ReportOperationError(error); }
                if (args.Contains("--startup") && args.Contains("--start-in-tray") && _tray is not null) AppWindow.Hide();
            }
            if (!preview) await Model.InitializeAsync();
            if (!preview && !demo)
            {
                if (Model.Connected) Model.RememberVpnState?.Invoke(true);
                if (Model.ZapretEnabled) Model.RememberZapretState?.Invoke(true);
                if (Model.TelegramProxyRunning) Model.RememberTelegramState?.Invoke(true);
                if (args.Contains("--startup")) await RestoreStartupComponentsAsync();
            }
            if (!preview && !demo) await ResumeElevatedActionAsync(args);
            var dialogName=args.FirstOrDefault(arg=>arg.StartsWith("--dialog="))?[9..];
            if(dialogName!=null)await ShowDesignDialogAsync(dialogName);
        };
    }
    private async Task ShowDesignDialogAsync(string name)
    {
        switch(name)
        {
            case "subscription":await SubscriptionDialogAsync();break;
            case "subscription-edit":await SubscriptionDialogAsync(Model.Subscriptions.FirstOrDefault());break;
            case "rule":await RuleDialogAsync();break;
            case "rule-edit":await RuleDialogAsync(Model.Rules.Count>0?Model.GetEditableRule(Model.Rules[0].Id):null);break;
            case "domain":await DomainDialogAsync();break;
            case "domain-edit":await DomainDialogAsync(Model.DomainSets.FirstOrDefault());break;
            case "ping":await PingSettingsDialogAsync();break;
            case "strategy":await StrategyDialogAsync();break;
            case "proxy":await ProxyConflictDialogAsync();break;
            case "yaml":ShowRulesYamlEditor();break;
            case "confirm":await ConfirmAsync("Подтвердить действие?","Пример окна подтверждения.");break;
        }
    }
    private void AddNavigation(string key, string title, string glyph, bool footer = false)
    {
        var item = new NavigationViewItem { Content = title, Tag = key, Icon = new FontIcon { Glyph = glyph } };
        _items[key] = item;
        if (footer) _navigation.FooterMenuItems.Add(item);else _navigation.MenuItems.Add(item);
    }
    private void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Model.Page)) Navigate(Model.Page);
    }
    private void Navigate(string key, bool refresh = false)
    {
        if (_currentPage == key && !refresh) return;
        foreach (var cleanup in _pageCleanup) cleanup();_pageCleanup.Clear();
        _currentPage = key;
        if (_items.TryGetValue(key, out var item)) _navigation.SelectedItem = item;
        _pageHost.Content = key switch
        {
            "servers" or "subscriptions" => Servers(), "rules" => Rules(), "zapret" => Dpi(),
            "telegram" => Telegram(), "domains" => Domains(), "diagnostics" => Diagnostics(),
            "settings" => Settings(), _ => Home()
        };
    }
    private void RefreshPage() => Navigate(_currentPage, true);
    private void ShowAutoReview() { _dpiTab = "Подбор";Model.Page = "zapret";RefreshPage(); }
    private void ShowWindow() { AppWindow.Show();Activate(); }
    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _startupRestoreStop.Cancel();
        try { await Model.ShutdownAsync(); }
        catch (Exception e) { App.WriteError(e); }
        finally { _tray?.Dispose();Close();Application.Current.Exit(); }
    }
    private async Task ConnectAsync()
    {
        try
        {
            if (_preview) return;
            if (Model.Selected == null && !Model.Connected) { _serversTab = "Подписки";Model.Page = "servers";return; }
            if (!Model.ConnectCommand.CanExecute(null)) return;
            var approved = !Model.WarnProxyConflict;
            if (!Model.Connected && Model.IsProxy && Model.WarnProxyConflict && Model.ShowProxyConflict)
            {
                approved = await ProxyConflictDialogAsync();
                if (!approved) return;
            }
            Model.ConfirmProxyConflict = () => approved;
            try { Model.ConnectCommand.Execute(null);await Model.ConnectCommand.Execution; }
            finally { Model.ConfirmProxyConflict = () => false; }
        }
        catch (Exception error) { Model.ReportOperationError(error); }
    }
    private static void ApplyTitleBarTheme(Window window, ElementTheme theme)
        => window.AppWindow.TitleBar.PreferredTheme = theme == ElementTheme.Dark
            ? Microsoft.UI.Windowing.TitleBarTheme.Dark : Microsoft.UI.Windowing.TitleBarTheme.Light;
    private Button Command(string label, Sol.Presentation.Command command, object? parameter = null, bool accent = false)
    {
        var button = new Button { Content = label, MinHeight = 36, Command = _preview ? null : command, CommandParameter = parameter };
        if (_preview) button.IsEnabled = false;
        if (accent) button.Style = Style("AccentButtonStyle");
        return button;
    }
    private static Border Panel(UIElement child) => new() { Child = child, Style = Style("Panel") };
    private static StackPanel Label(string title, string detail)
    {
        var label = Stack(Text(title, "FieldTitle"), Text(detail, "Caption"));label.Spacing = 4;return label;
    }
    private FrameworkElement Page(string title, string detail, params UIElement[] children)
    {
        var body = new StackPanel { Spacing = (double)Application.Current.Resources["SolPageGap"], MaxWidth = (double)Application.Current.Resources["SolContentWidth"], HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(32, 28, 32, 24) };
        var headingText = Text(title, "PageTitle");headingText.Name = "PageHeadingText";headingText.VerticalAlignment = VerticalAlignment.Center;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(headingText, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        var heading = new Border { Child = headingText };
        var head = Stack(heading);if (!string.IsNullOrWhiteSpace(detail)) head.Children.Add(Text(detail, "Caption"));
        head.Spacing = 8;head.Margin = new(0, 0, 0, 8);body.Children.Add(head);
        foreach (var child in children) body.Children.Add(child);
        if (_foundation.IsDemo) body.Children.Add(Text("Демонстрационный режим · изменения действуют до перезапуска", "Caption"));
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        void LayoutHeader()
        {
            var minimal = _navigation.DisplayMode == NavigationViewDisplayMode.Minimal;
            var side = scroll.ActualWidth < 640 ? 16 : 32;
            body.Margin = new(side, minimal ? 0 : 28, side, 24);
            heading.Height = minimal ? 48 : double.NaN;
            heading.Margin = minimal ? new(48, 0, 0, 0) : new(0);
            headingText.TextWrapping = minimal ? TextWrapping.NoWrap : TextWrapping.Wrap;
            headingText.TextTrimming = minimal ? TextTrimming.CharacterEllipsis : TextTrimming.None;
        }
        scroll.SizeChanged += (_, _) => LayoutHeader();
        Windows.Foundation.TypedEventHandler<NavigationView, NavigationViewDisplayModeChangedEventArgs> modeChanged = (_, _) => LayoutHeader();
        _navigation.DisplayModeChanged += modeChanged;_pageCleanup.Add(() => _navigation.DisplayModeChanged -= modeChanged);
        LayoutHeader();
        return scroll;
    }
    private void Watch(Action update)
    {
        update();
        PropertyChangedEventHandler handler = (_, _) => update();Model.PropertyChanged += handler;
        _pageCleanup.Add(() => Model.PropertyChanged -= handler);
    }
    private static Border MarkedRow(UIElement content, bool selected, bool favorite)
        => new() { Child = content, Tag = "SolListRow", Style = Style(selected ? "SelectedListRow" : favorite ? "FavoriteListRow" : "ListRow") };
    private TextBlock Live(Func<string> text, string? style = null)
    {
        var block = Text("", style);Watch(() => { block.Text = text();block.Visibility = string.IsNullOrWhiteSpace(block.Text) ? Visibility.Collapsed : Visibility.Visible; });return block;
    }
    private TextBlock LiveCollection(System.Collections.Specialized.INotifyCollectionChanged source, Func<string> text, string? style = null)
    {
        var block = Live(text, style);
        System.Collections.Specialized.NotifyCollectionChangedEventHandler changed = (_, _) =>
        {
            block.Text = text();block.Visibility = string.IsNullOrWhiteSpace(block.Text) ? Visibility.Collapsed : Visibility.Visible;
        };
        source.CollectionChanged += changed;_pageCleanup.Add(() => source.CollectionChanged -= changed);
        return block;
    }
    private TextBox Input(string placeholder, Func<string> read, Action<string> write)
    {
        var box = new TextBox { PlaceholderText = placeholder, Text = read(), HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, placeholder);
        box.TextChanged += (_, _) => write(box.Text);return box;
    }
    private CheckBox Check(string label, Func<bool> read, Action<bool> write)
    {
        var control = new CheckBox { Content = label, IsChecked = read() };
        var syncing = false;
        control.Click += (_, _) => { if (!syncing) write(control.IsChecked == true); };
        Watch(() => { syncing = true;control.IsChecked = read();control.IsEnabled = !_preview && !Model.IsBusy;syncing = false; });return control;
    }
    private ToggleSwitch Toggle(string name, Func<bool> read, Sol.Presentation.Command command)
    {
        var toggle = new ToggleSwitch { OnContent = "Включён", OffContent = "Выключен", IsOn = read() };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, name);
        var syncing = false;
        toggle.Toggled += (_, _) => { if (!syncing && command.CanExecute(null) && !_preview) command.Execute(null); };
        void Sync() { syncing = true;toggle.IsOn = read();toggle.IsEnabled = !_preview && command.CanExecute(null);syncing = false; }
        EventHandler changed = (_, _) => Sync();
        command.CanExecuteChanged += changed;
        _pageCleanup.Add(() => command.CanExecuteChanged -= changed);
        Watch(Sync);return toggle;
    }
    private static Pivot Tabs(string[] names, string selected, Action<string> change)
    {
        var pivot = new Pivot { Margin = new(-12, -4, 0, 0) };
        pivot.Resources["PivotHeaderItemFontSize"] = 16d;
        foreach (var name in names) pivot.Items.Add(new PivotItem { Header = name });
        pivot.SelectedIndex = Math.Max(0, Array.IndexOf(names, selected));
        pivot.SelectionChanged += (_, _) => { if (pivot.SelectedItem is PivotItem { Header: string title } && title != selected) change(title); };
        return pivot;
    }
    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = _activeDialog = new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = _root.RequestedTheme, Title = title, Content = Text(message), PrimaryButtonText = "Продолжить", CloseButtonText = "Отмена", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
