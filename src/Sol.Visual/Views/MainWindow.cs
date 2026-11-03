using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Sol.Visual.Demo;
using Windows.Graphics;

namespace Sol.Visual;

public sealed partial class MainWindow : Window
{
    public DemoViewModel Model { get; }
    private readonly Grid _root = new();
    private readonly NavigationView _navigation = new();
    private readonly ContentControl _pageHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly List<Action> _pageCleanup = [];
    private readonly Dictionary<string, NavigationViewItem> _items = [];
    private readonly bool _preview;
    private bool _exiting;
    private TrayIcon? _tray;
    private string _currentPage = "";
    private string _serversTab = "Серверы", _dpiTab = "Стратегии", _domainsTab = "Свои наборы";

    public MainWindow(bool preview)
    {
        _preview = false;
        Title = "SOL · Визуальный проект";
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(1160, 840));
        Model = new DemoViewModel();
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
        _navigation.PaneHeader = new TextBlock { Text = "SOL", FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new(16, 8, 0, 16) };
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
        Model.AutoReviewRequested += ShowAutoReview;
        // The shared connection method has a synchronous confirmation hook. Prompt
        // before executing it, then grant approval only for that one invocation.
        Closed += (_, _) => { _rulesYamlWindow?.ForceClose();foreach (var cleanup in _pageCleanup) cleanup();_pageCleanup.Clear();_tray?.Dispose();Model.PropertyChanged -= ModelChanged;Model.AutoReviewRequested -= ShowAutoReview;Model.Dispose(); };
        if (!preview) _tray = new TrayIcon(this, () => DispatcherQueue.TryEnqueue(ShowWindow), () => DispatcherQueue.TryEnqueue(async () => await ExitAsync()), () => [Model.VpnStateTitle, Model.ZapretRunLabel, Model.TelegramProxyRunning ? "Telegram: включён" : "Telegram: выключен"]);
        var args = Environment.GetCommandLineArgs();
        var page = args.FirstOrDefault(a => a.StartsWith("--page="))?[7..] ?? "home";
        if (!_items.ContainsKey(page)) page = "home";
        var tab = args.FirstOrDefault(a=>a.StartsWith("--tab="))?[6..];
        if(tab != null) { if(page=="servers")_serversTab=tab;else if(page=="zapret")_dpiTab=tab;else if(page=="domains")_domainsTab=tab; }
        Model.ApplyDisplayState(args.FirstOrDefault(a=>a.StartsWith("--state="))?[8..] ?? "default");
        Model.Page = page;Navigate(page);
        _root.Loaded += async (_, _) =>
        {
            var headerCapture = args.FirstOrDefault(a => a.StartsWith("--capture-headers="))?[18..];
            if (headerCapture != null) { await CaptureCompactHeadersAsync(Path.GetFullPath(headerCapture));return; }
            var capture = args.FirstOrDefault(a => a.StartsWith("--capture="))?[10..];
            if (capture != null) { await CapturePreviewAsync(Path.GetFullPath(capture));return; }
            if (!preview) await Model.InitializeAsync();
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
        CancelRuleDrag();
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
        try { await Model.ShutdownAsync(); }
        catch (Exception e) { App.WriteError(e); }
        finally { _tray?.Dispose();Close();Application.Current.Exit(); }
    }
    private async Task ConnectAsync()
    {
        if (_preview) return;
        if (Model.Selected == null && !Model.Connected) { _serversTab = "Подписки";Model.Page = "servers";return; }
        if (!Model.ConnectCommand.CanExecute(null)) return;
        var approved = false;
        if (!Model.Connected && Model.IsProxy && Model.WarnProxyConflict && Model.ShowProxyConflict)
        {
            approved = await ProxyConflictDialogAsync();
            if (!approved) return;
        }
        Model.ConfirmProxyConflict = () => approved;
        Model.ConnectCommand.Execute(null);
        Model.ConfirmProxyConflict = () => false;
    }
    private static Style Style(string key) => (Style)Application.Current.Resources[key];
    private static void ApplyTitleBarTheme(Window window, ElementTheme theme)
        => window.AppWindow.TitleBar.PreferredTheme = theme == ElementTheme.Dark
            ? Microsoft.UI.Windowing.TitleBarTheme.Dark : Microsoft.UI.Windowing.TitleBarTheme.Light;
    private static TextBlock Text(string text, string? style = null)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Style = style == null ? null : Style(style) };
        if (style is "PageTitle" or "SectionTitle") Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(block, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return block;
    }
    private static StackPanel Stack(params UIElement[] children)
    {
        var stack = new StackPanel { Spacing = 12 };
        foreach (var child in children) stack.Children.Add(child);return stack;
    }
    private static WrapPanel Actions(params UIElement[] children)
    {
        var panel = new WrapPanel();foreach (var child in children) panel.Children.Add(child);return panel;
    }
    private static Button Button(string label, Action action, bool accent = false)
    {
        var button = new Button { Content = label, MinHeight = 36 };
        if (accent) button.Style = Style("AccentButtonStyle");
        button.Click += (_, _) => action();return button;
    }
    private Button Command(string label, Sol.Visual.Demo.Command command, object? parameter = null, bool accent = false)
    {
        var button = new Button { Content = label, MinHeight = 36, Command = _preview ? null : command, CommandParameter = parameter };
        if (_preview) button.IsEnabled = false;
        if (accent) button.Style = Style("AccentButtonStyle");
        return button;
    }
    private static Border Panel(UIElement child) => new() { Child = child, Style = Style("Panel") };
    private static Grid Row(FrameworkElement body, FrameworkElement action)
    {
        var grid = new Grid { ColumnSpacing = 16, RowSpacing = 0, MinHeight = 36 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(body);grid.Children.Add(action);Grid.SetColumn(action, 1);
        action.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        grid.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 510;
            grid.RowSpacing = narrow ? 8 : 0;
            Grid.SetColumn(action, narrow ? 0 : 1);Grid.SetRow(action, narrow ? 1 : 0);Grid.SetColumnSpan(action, narrow ? 2 : 1);
            Grid.SetColumnSpan(body, narrow ? 2 : 1);
        };
        return grid;
    }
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
        var feedback = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational };
        Watch(() => {
            feedback.Message = Model.Message;
            feedback.IsOpen = !string.IsNullOrWhiteSpace(Model.Message) && Model.Message != "Визуальный проект · демонстрационные данные" && !(Model.VpnHasError && _currentPage == "home");
        });
        var demoNote = Text("Демонстрационный режим · изменения действуют до перезапуска", "Caption");
        demoNote.Margin = new(0, 8, 0, 0);body.Children.Add(feedback);
        body.Children.Add(demoNote);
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
    private static void WatchElement(FrameworkElement element, INotifyPropertyChanged source, Action update)
    {
        var subscribed = false;
        PropertyChangedEventHandler handler = (_, _) => update();
        element.Loaded += (_, _) => { if (!subscribed) { subscribed = true;source.PropertyChanged += handler; }update(); };
        element.Unloaded += (_, _) => { if (subscribed) { subscribed = false;source.PropertyChanged -= handler; } };
        update();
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
    private ToggleSwitch Toggle(string name, Func<bool> read, Sol.Visual.Demo.Command command)
    {
        var toggle = new ToggleSwitch { OnContent = "Включён", OffContent = "Выключен", IsOn = read() };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, name);
        var syncing = false;
        toggle.Toggled += (_, _) => { if (!syncing && command.CanExecute(null) && !_preview) command.Execute(null); };
        Watch(() => { syncing = true;toggle.IsOn = read();toggle.IsEnabled = !_preview && command.CanExecute(null);syncing = false; });return toggle;
    }
    private static ListView List(System.Collections.IEnumerable items, Func<object, UIElement> render, double height = 440)
    {
        var list = new ListView { ItemsSource = items, SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false, MaxHeight = height, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        list.ContainerContentChanging += (_, e) =>
        {
            if (!e.InRecycleQueue)
            {
                e.ItemContainer.Padding = new(0);e.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                var content = render(e.Item);
                e.ItemContainer.ContentTemplate = null;e.ItemContainer.Content = content is Border { Tag: "SolListRow" } ? content : new Border { Child = content, Style = Style("ListRow") };e.Handled = true;
            }
        };
        return list;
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
        var dialog = new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = _root.RequestedTheme, Title = title, Content = Text(message), PrimaryButtonText = "Продолжить", CloseButtonText = "Отмена", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
