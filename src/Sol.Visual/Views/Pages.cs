using static Sol.Visual.Shared.UiElements;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Sol.Presentation;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private Button FavoriteStar(bool favorite, Command command, object parameter)
    {
        var button = Command("", command, parameter);
        button.Content = new FontIcon { Glyph = favorite ? "\uE735" : "\uE734", FontSize = 18 };
        button.Style = Style("SubtleButtonStyle");button.MinWidth = 40;button.MinHeight = 40;
        button.Padding = new(8);button.Tag = "FavoriteButton";
        var hint = favorite ? "Убрать из избранного" : "Добавить в избранное";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, hint);
        ToolTipService.SetToolTip(button, hint);
        return button;
    }
    private static Grid SelectionRow(FrameworkElement body, FrameworkElement actions)
    {
        var grid = new Grid { ColumnSpacing = 12, MinHeight = 40 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        body.VerticalAlignment = actions.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(body);grid.Children.Add(actions);Grid.SetColumn(actions, 1);return grid;
    }
    private void WatchSelection(ListView list, object view, Action sync)
    {
        Watch(sync);list.Loaded += (_, _) => sync();
        if (view is not System.Collections.Specialized.INotifyCollectionChanged changes) return;
        System.Collections.Specialized.NotifyCollectionChangedEventHandler handler = (_, _) => DispatcherQueue.TryEnqueue(() => { if (list.IsLoaded) sync(); });
        changes.CollectionChanged += handler;_pageCleanup.Add(() => changes.CollectionChanged -= handler);
    }
    private FrameworkElement Home()
    {
        var shield = new FontIcon { Glyph = "\uE83D", FontSize = 30 };
        var shieldSurface = new Border { Child = shield, Width = 54, Height = 54, Style = Style("ShieldSurface") };
        Watch(() => shield.Style = Style(Model.Connected ? "SuccessIcon" : Model.VpnHasError ? "ErrorIcon" : "NeutralIcon"));
        var state = Live(() => Model.Profiles.Count == 0 ? "Добавьте первый сервер" : Model.VpnStateTitle, "StatusTitle");
        var ring = new ProgressRing { Width = 20, Height = 20 };
        shieldSurface.Child = null;
        var shieldContent = new Grid();shieldContent.Children.Add(shield);shieldContent.Children.Add(ring);shieldSurface.Child = shieldContent;
        Watch(() => { ring.IsActive = Model.VpnTransition;ring.Visibility = Model.VpnTransition ? Visibility.Visible : Visibility.Collapsed;shield.Visibility = Model.VpnTransition ? Visibility.Collapsed : Visibility.Visible; });
        var title = Stack(Text("СОЕДИНЕНИЕ VPN", "Caption"), state);
        title.Spacing = 4;
        title.HorizontalAlignment = HorizontalAlignment.Left;
        title.VerticalAlignment = VerticalAlignment.Center;
        state.TextAlignment = TextAlignment.Left;
        state.Name = "VpnStateText";
        var power = Button("Подключиться", () => _ = ConnectAsync(), true);power.MinWidth = 150;power.MinHeight = 40;
        Watch(() => { power.Content = Model.Profiles.Count == 0 ? "Добавить подписку" : Model.VpnActionTitle;power.IsEnabled = !_preview && !Model.IsBusy; });
        var statusHeader = new Grid { Name = "VpnStatusHeader", ColumnSpacing = 12, RowSpacing = 12 };
        statusHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        statusHeader.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        statusHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        statusHeader.RowDefinitions.Add(new());statusHeader.RowDefinitions.Add(new() { Height = GridLength.Auto });
        shieldSurface.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(title, 1);Grid.SetColumn(power, 2);
        statusHeader.Children.Add(shieldSurface);statusHeader.Children.Add(title);statusHeader.Children.Add(power);
        statusHeader.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 520;
            Grid.SetColumn(power, narrow ? 0 : 2);Grid.SetColumnSpan(power, narrow ? 3 : 1);Grid.SetRow(power, narrow ? 1 : 0);
            power.HorizontalAlignment = narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        };
        var status = Panel(Stack(
            statusHeader,
            Actions(Command("Переподключить", Model.ReconnectCommand)),
            new Border { Style = Style("Divider") },
            Row(Stack(Live(() => Model.SelectedName), Live(() => Model.Selected == null ? "Сервер не выбран" : SubscriptionSummary(Model.Selected.SubscriptionId), "Caption")), Button("Выбрать сервер  ›", () => Model.Page = "servers"))));
        status.Style = Style("ConnectionPanel");
        var capture = new ComboBox { ItemsSource = new[] { "Системный прокси", "TUN" }, SelectedIndex = Model.IsTun ? 1 : 0, MinWidth = 170 };
        var syncingModes = false;
        capture.SelectionChanged += (_, _) => { if (!syncingModes && Model.CaptureCommand.CanExecute(null)) Model.CaptureCommand.Execute(capture.SelectedIndex == 1 ? "tun" : "proxy"); };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(capture, "Способ подключения VPN");
        var routing = new ComboBox { ItemsSource = new[] { "По правилам", "Глобально" }, SelectedIndex = Model.IsGlobal ? 1 : 0, MinWidth = 170 };
        routing.SelectionChanged += (_, _) => { if (!syncingModes && Model.RoutingCommand.CanExecute(null)) Model.RoutingCommand.Execute(routing.SelectedIndex == 1 ? "global" : "rules"); };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(routing, "Маршрутизация VPN");
        Watch(() => { syncingModes = true;capture.SelectedIndex = Model.IsTun ? 1 : 0;routing.SelectedIndex = Model.IsGlobal ? 1 : 0;syncingModes = false;capture.IsEnabled = routing.IsEnabled = Model.CanConfigure && !_preview; });
        var failure = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false, ActionButton = Button("Диагностика", () => Model.Page = "diagnostics") };
        Watch(() => { failure.IsOpen = Model.VpnHasError;failure.Message = Model.Message; });
        return Page("Подключение", "Управляйте VPN, маршрутизацией и независимыми инструментами", status, failure,
            Text("Маршрутизация", "SectionTitle"), Panel(Stack(Row(Label("Подключение", "Системный прокси или виртуальный интерфейс TUN"), capture), Row(Label("Трафик", "Область маршрутизации выбранного VPN"), routing))),
            Text("Независимые инструменты", "SectionTitle"),
            Panel(Stack(Row(Stack(Text("Обход DPI", "FieldTitle"), Live(() => Model.ZapretDescription, "Caption")), Toggle("Обход DPI", () => Model.ZapretEnabled, Model.ZapretCommand)),
                Row(Stack(Text("Telegram-прокси", "FieldTitle"), Live(() => Model.TelegramProxyStatus, "Caption")), Toggle("Telegram-прокси", () => Model.TelegramProxyRunning, Model.ToggleTelegramCommand)))),
            Text("VPN, обход DPI и Telegram включаются независимо. Смешанное правило не запускает выключенный zapret2.", "Caption"));
    }
    private FrameworkElement Servers()
    {
        var tabs = Tabs(["Серверы", "Подписки", "Группы"], _serversTab, tab => { _serversTab = tab;RefreshPage(); });
        if (_serversTab == "Группы") return GroupsView(tabs);
        if (_serversTab == "Подписки")
        {
            var list = List(Model.Subscriptions, o =>
            {
                var sub = (SubscriptionInfo)o;
                return Row(Label(sub.Name, $"{sub.ExpiryDescription}\n{sub.Count} серверов · Обновлено {sub.UpdatedAt.ToLocalTime():dd.MM.yyyy HH:mm}"), Actions(
                    Command("Обновить", Model.RefreshSubscriptionCommand, sub),
                    Button("Изменить", () => _ = SubscriptionDialogAsync(sub)),
                    Button("Удалить", async () => { if (await ConfirmAsync("Удалить подписку?", "Её серверы будут удалены с этого устройства.")) Model.DeleteSubscriptionCommand.Execute(sub); })));
            });
            list.Name = "SubscriptionsList";list.SelectionMode = ListViewSelectionMode.Single;
            list.SelectedItem = Model.Subscriptions.FirstOrDefault(s => s.Id == Model.SelectedSubscriptionId);
            list.SelectionChanged += (_, e) => { if (e.AddedItems.FirstOrDefault() is SubscriptionInfo sub) Model.SelectedSubscriptionId = sub.Id; };
            return Page("Серверы", "Сохранённые серверы и подписки", tabs,
                Actions(Button("Добавить подписку", () => _ = SubscriptionDialogAsync(), true), Command("Обновить все", Model.RefreshCommand)),
                list, Live(() => Model.Subscriptions.Count == 0 ? "Подписок пока нет. Добавьте HTTPS-ссылку подписки." : "Нажмите на подписку, чтобы выбрать её и отфильтровать список серверов. Активное подключение не меняется.", "Caption"));
        }
        var search = Input("Поиск серверов", () => Model.Search, value => Model.Search = value);
        var servers = List(Model.ServersView, o =>
        {
            var server = (ServerProfile)o;
            var favorite = Model.IsServerFavorite(server.Id);
            var name = Text(server.Name);name.TextWrapping = TextWrapping.NoWrap;name.TextTrimming = TextTrimming.CharacterEllipsis;name.VerticalAlignment = VerticalAlignment.Center;
            var ping = Text(Model.ServerPing(server.Id), "Caption");ping.MinWidth = 76;ping.TextAlignment = TextAlignment.Right;ping.VerticalAlignment = VerticalAlignment.Center;
            WatchElement(ping, Model, () => ping.Text = Model.ServerPing(server.Id));
            return SelectionRow(name, SelectionRow(ping, FavoriteStar(favorite, Model.FavoriteCommand, server)));
        });
        servers.Name = "ServersList";servers.SelectionMode = ListViewSelectionMode.Single;servers.IsItemClickEnabled = true;
        var syncingServer = false;
        void SyncServerSelection() { syncingServer = true;servers.SelectedItem = Model.ServersView.Cast<ServerProfile>().FirstOrDefault(server => server.Id == Model.Selected?.Id);syncingServer = false; }
        servers.SelectionChanged += (_, e) =>
        {
            if (syncingServer || e.AddedItems.FirstOrDefault() is not ServerProfile server) return;
            if (Model.ChooseCommand.CanExecute(server)) Model.ChooseCommand.Execute(server);SyncServerSelection();
        };
        WatchSelection(servers, Model.ServersView, SyncServerSelection);
        var pingAll = Button("Проверить пинг", async () => { if (!_preview) await Model.CheckServerPingsAsync(); });
        Watch(() => { pingAll.Content = Model.IsPingingServers ? "Остановить проверку" : "Проверить пинг";pingAll.IsEnabled = !_preview && Model.Profiles.Count > 0; });
        var empty = LiveCollection(Model.ServersView, () => Model.Profiles.Count == 0 ? "Добавьте первую подписку, чтобы увидеть серверы." : !Model.ServersView.Cast<object>().Any() ? "Ничего не найдено. Измените запрос или фильтр." : $"Показано: {Model.ServersView.Count} из {Model.Profiles.Count}", "Caption");
        return Page("Серверы", "Нажмите на строку, чтобы выбрать сервер", tabs, search,
            Actions(Check("Избранное", () => Model.FavoritesOnly, _ => Model.FavoriteFilterCommand.Execute(null)), pingAll, Button("Добавить подписку", () => _ = SubscriptionDialogAsync())),
            servers, empty, Live(() => Model.ServerPingDescription, "Caption"));
    }
    private string SubscriptionSummary(string subscriptionId)
    {
        var subscription = Model.Subscriptions.FirstOrDefault(s => s.Id == subscriptionId);
        return subscription == null ? "Подписка · Срок не указан" : $"{subscription.Name} · {subscription.ExpiryDescription}";
    }
    private FrameworkElement Rules()
    {
        var rules = new Features.Rules.RulesListView(Model,
            id => RuleDialogAsync(Model.GetEditableRule(id)), ConfirmAsync, _preview);
        _pageCleanup.Add(rules.Dispose);
        return Page("Правила", "Условия и порядок маршрутизации трафика", Row(Input("Поиск правил", () => Model.RuleSearch, v => Model.RuleSearch = v), Actions(Button("YAML-редактор", ShowRulesYamlEditor), Button("Добавить правило", () => _ = RuleDialogAsync(), true))),
            Live(() => Model.IsGlobal ? "Глобальный VPN: область применения исключений определяется ядром." : "Перетащите правило за захват слева, чтобы изменить приоритет.", "Caption"), rules,
            LiveCollection(Model.RulesView, () => Model.RulesView.Cast<object>().Any() ? $"Правил: {Model.RulesView.Cast<object>().Count()}" : "Правила не найдены. Измените запрос или добавьте правило.", "Caption"),
            Live(() => Model.AutoPreferVpn ? "AUTO. Приоритет VPN; если он выключен — zapret." : "AUTO. Приоритет zapret; если он выключен — VPN.", "Caption"));
    }
    private FrameworkElement Dpi()
    {
        var toggle = Panel(Stack(Row(Stack(Text("Обход DPI", "SectionTitle"), Live(() => Model.ZapretRunLabel + " · " + Model.ZapretActiveName, "Caption")), Toggle("Обход DPI", () => Model.ZapretEnabled, Model.ZapretCommand)),
            Check("Глобальный режим обхода", () => Model.ZapretGlobal, v => Model.ZapretGlobal = v)));
        var tabs = Tabs(["Стратегии", "Подбор", "Источники и настройки"], _dpiTab, tab => { _dpiTab = tab;RefreshPage(); });
        if (_dpiTab == "Подбор")
        {
            var scope = new ComboBox { ItemsSource = new[] { "YouTube + Discord", "YouTube", "Discord" }, SelectedIndex = Model.ScopeBoth ? 0 : Model.ScopeYouTube ? 1 : 2 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(scope, "Сервисы для подбора стратегии");
            scope.SelectionChanged += (_, _) => { Model.ScopeBoth = scope.SelectedIndex == 0;Model.ScopeYouTube = scope.SelectedIndex == 1;Model.ScopeDiscord = scope.SelectedIndex == 2; };
            Watch(() => scope.IsEnabled = !Model.IsAutoRunning);
            var scopeRow = SelectionRow(Text("Сервисы для проверки"), scope);scopeRow.MinHeight = 32;
            var scopeSettings = Stack(scopeRow, Check("Быстрый режим", () => Model.FastStrategyCheck, v => Model.FastStrategyCheck = v));scopeSettings.Spacing = 2;
            var progress = new ProgressBar { IsIndeterminate = true };Watch(() => progress.Visibility = Model.IsAutoRunning ? Visibility.Visible : Visibility.Collapsed);
            return Page("Обход DPI", "Подбор стратегии на текущем подключении", toggle, tabs,
                Panel(Stack(scopeSettings,
                    Actions(Command("Начать подбор", Model.AutoCheckCommand, accent: true), Command("Собрать комбо", Model.GenerateStrategyCommand), Command("Остановить", Model.StopAutoCommand)), progress,
                    Live(() => Model.AutoStatus), Live(() => Model.AutoBestLabel, "Caption"), Command("Выбрать лучший вариант", Model.ApplyAutoBestCommand))),
                List(Model.AutoScoresView, o => { var score = (StrategyScore)o;return Row(Label(score.Name, score.Summary), Command("☆", Model.FavoriteZapretCommand, score.Id)); }, 320),
                ProbeResults(), Text("Проверяются TLS 1.2, TLS 1.3 и HTTPS. Результат не подтверждает работу видео, звонков или скорость скачивания.", "Caption"));
        }
        if (_dpiTab == "Источники и настройки")
        {
            var processing = Text("Параметры обработки", "SectionTitle");
            Watch(() => ToolTipService.SetToolTip(processing, Model.ZapretTimestampHint + "\n" + Model.ZapretSettingsStatus));
            var quic = Check("Обработка QUIC", () => Model.ZapretQuic, v => Model.ZapretQuic = v);
            ToolTipService.SetToolTip(quic, "Обрабатывать QUIC выбранной стратегией zapret2. Изменения применяются при включённом обходе.");
            var voice = Check("Голос Discord", () => Model.ZapretVoice, v => Model.ZapretVoice = v);
            ToolTipService.SetToolTip(voice, "Обрабатывать голосовой трафик Discord выбранной стратегией zapret2.");
            var report = new Expander { Name = "CatalogLoadReport", Header = Text("Отчёт последней загрузки"), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = Live(() => Model.ZapretOnlineStatus, "Caption") };
            return Page("Обход DPI", "", toggle, tabs,
                Text("Стратегии с GitHub", "SectionTitle"),
                CatalogSourceCard("flowseal", "Flowseal", "Flowseal/zapret-discord-youtube", "Стратегии первого zapret, адаптированные для zapret2. Вместе с ними загружаются необходимые списки и шаблоны.", Model.LoadFlowsealCatalogCommand, () => Model.AutoUpdateFlowsealCatalog, value => Model.AutoUpdateFlowsealCatalog = value, () => Model.FlowsealSourceStatus),
                CatalogSourceCard("asterlike", "Asterlike", "Asterlike/zapret2UI", "Совместимые стратегии zapret2 из каталога Asterlike.", Model.LoadAsterlikeCatalogCommand, () => Model.AutoUpdateAsterlikeCatalog, value => Model.AutoUpdateAsterlikeCatalog = value, () => Model.AsterlikeSourceStatus),
                CatalogSourceCard("noob", "TheFirstNoob", "TheFirstNoob/Zapret-2-GUI", "Совместимые стратегии zapret2 из каталога TheFirstNoob.", Model.LoadNoobCatalogCommand, () => Model.AutoUpdateNoobCatalog, value => Model.AutoUpdateNoobCatalog = value, () => Model.NoobSourceStatus),
                report, processing, Panel(Stack(quic, voice)));
        }
        var list = List(Model.ZapretPresetsView, o =>
        {
            var preset = (ZapretPreset)o;
            var rating = Model.ZapretScores.TryGetValue(preset.Id, out var score) ? score.Summary : "Не проверена";
            var favorite = Model.ZapretFavoriteIds.Contains(preset.Id);
            return SelectionRow(Label(preset.DisplayName, preset.Source + " · " + rating), FavoriteStar(favorite, Model.FavoriteZapretCommand, preset.Id));
        });
        list.Name = "StrategiesList";list.SelectionMode = ListViewSelectionMode.Single;list.IsItemClickEnabled = true;
        var syncingStrategy = false;
        void SyncStrategySelection() { syncingStrategy = true;list.SelectedItem = Model.ZapretPresetsView.Cast<ZapretPreset>().FirstOrDefault(preset => preset.Id == Model.SelectedZapretPreset.Id);syncingStrategy = false; }
        list.SelectionChanged += (_, e) =>
        {
            if (syncingStrategy || e.AddedItems.FirstOrDefault() is not ZapretPreset preset) return;
            if (Model.CanEditZapret) Model.SelectedZapretPreset = preset;SyncStrategySelection();
        };
        WatchSelection(list, Model.ZapretPresetsView, SyncStrategySelection);
        return Page("Обход DPI", "Стратегии zapret2 работают независимо от VPN", toggle, tabs,
            Input("Поиск стратегий", () => Model.ZapretSearch, v => Model.ZapretSearch = v),
            Actions(Check("Избранное", () => Model.ZapretFavoritesOnly, v => Model.ZapretFavoritesOnly = v), Command("Проверить", Model.ZapretProbeCommand),
                Button("Очистить каталоги", async () => { if (await ConfirmAsync("Удалить загруженные каталоги?", "Встроенные и собственные стратегии сохранятся. Для возврата загруженных вариантов потребуется повторная загрузка источника.")) Model.ClearZapretCatalogCommand.Execute(null); }), Command("Перечитать", Model.RestoreZapretCatalogCommand)),
            LiveCollection(Model.ZapretPresetsView, () => $"Показано: {Model.ZapretPresetsView.Count} из {Model.Presets.Count} · {Model.ZapretSettingsStatus}", "Caption"), list,
            LiveCollection(Model.ZapretPresetsView, () => Model.ZapretPresetsView.Cast<object>().Any() ? "" : "Стратегии не найдены. Измените запрос или отключите фильтр избранного.", "Caption"),
            new Expander { Header = "Параметры выбранной стратегии", HorizontalAlignment = HorizontalAlignment.Stretch, Content = Stack(Live(() => Model.SelectedZapretPreset.Description, "Caption"), Button("Просмотр и редактирование аргументов", () => _ = StrategyDialogAsync())) },
            Live(() => Model.ZapretProbeResult, "Caption"), Text("QUIC и голос Discord доступны во вкладке «Источники и настройки».", "Caption"));
    }
    private FrameworkElement ProbeResults() => List(Model.ZapretProbeRows, o =>
    {
        var row = (ProbeRow)o;
        var text = Text(row.Domain + " · " + row.Tls12 + " / " + row.Tls13 + " / " + row.Https);
        WatchElement(text, row, () => text.Text = row.Domain + " · " + row.Tls12 + " / " + row.Tls13 + " / " + row.Https);
        return text;
    }, 280);
    private FrameworkElement Telegram()
    {
        var secret = new TextBox { Header = "Секрет подключения", Text = "••••••••••••••••", IsReadOnly = true };
        Button? reveal = null;
        reveal = Button("Показать секрет", () => {
            var show = secret.Text.StartsWith('•');
            secret.Text = show ? Model.TelegramProxySecret : "••••••••••••••••";
            reveal!.Content = show ? "Скрыть секрет" : "Показать секрет";
        });
        return Page("Telegram", "Локальный MTProto → WebSocket-прокси",
            Panel(Row(Stack(Text("Telegram-прокси", "SectionTitle"), Live(() => Model.TelegramProxyStatus, "Caption")), Toggle("Telegram-прокси", () => Model.TelegramProxyRunning, Model.ToggleTelegramCommand))),
            Panel(Stack(Live(() => "Адрес: " + Model.TelegramProxyEndpoint),
                Row(TelegramPortInput(), Command("Применить порт", Model.ApplyTelegramPortCommand)), Row(secret, reveal),
                Actions(Command("Открыть в Telegram", Model.OpenTelegramCommand, accent: true), Command("Копировать ссылку", Model.CopyTelegramCommand)))),
            Panel(Stack(Text("Проверка соединения", "SectionTitle"), Row(Stack(Text("Переписка"), Live(() => Model.TelegramChatResult, "Caption")), Command("Проверить переписку", Model.CheckTelegramChatCommand)),
                Row(Stack(Text("Медиа"), Live(() => Model.TelegramMediaResult, "Caption")), Command("Проверить медиа", Model.CheckTelegramMediaCommand)),
                Actions(Command("Копировать диагностику", Model.CopyTelegramDiagnosticsCommand)))),
            Text("Проверки переписки и медиа выполняются отдельно и показываются отдельными строками результата. Прокси использует прямые и резервные пути и не зависит от VPN и zapret2.", "Caption"));
    }
    private FrameworkElement Diagnostics()
    {
        var query = "";var component = "Все";
        var log = new DiagnosticSnapshot();var pending = true;var active = true;
        var timer = DispatcherQueue.CreateTimer();timer.Interval = TimeSpan.FromMilliseconds(120);
        timer.Tick += (_, _) => { if (active && pending) { pending = false;log.Refresh(Model.Events, query, component); } };
        System.Collections.Specialized.NotifyCollectionChangedEventHandler handler = (_, _) => pending = true;Model.Events.CollectionChanged += handler;
        timer.Start();log.Refresh(Model.Events, query, component);
        _pageCleanup.Add(() => { active = false;timer.Stop();Model.Events.CollectionChanged -= handler; });
        var search = new TextBox { PlaceholderText = "Поиск в журнале" };Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, "Поиск в журнале");search.TextChanged += (_, _) => { query = search.Text;pending = true; };
        var components = new ComboBox { ItemsSource = new[] { "Все", "mihomo", "zapret", "Telegram" }, SelectedIndex = 0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(components, "Компонент журнала");
        components.SelectionChanged += (_, _) => { component = components.SelectedItem as string ?? "Все";pending = true; };
        var list = List(log, o => { var text = Text((string)o);text.FontSize = 13;text.FontFamily = new("Consolas");text.IsTextSelectionEnabled = true;text.MaxLines = 6;text.TextTrimming = TextTrimming.CharacterEllipsis;return text; }, 420);
        list.Name = "DiagnosticLogList";list.Height = 420;
        return Page("Диагностика", "Проверка соединения, сообщения компонентов и восстановление сети",
            new Features.Diagnostics.EngineDiagnosticsView(_foundation.Model),
            Panel(Stack(Live(() => Model.Status, "SectionTitle"), Live(() => Model.Health, "Caption"), Actions(Command("Проверить HTTPS", Model.CheckCommand), Command("Сообщения компонентов", Model.ComponentDiagnosticsCommand)),
                Button("Восстановить сеть", async () => { if (_preview) return;if (await ConfirmAsync("Восстановить сеть?", "SOL остановит сетевые компоненты и попробует восстановить системный прокси, TUN и изменённые TCP timestamps. Результат появится в журнале.")) Model.RecoverCommand.Execute(null); }))),
            Text("Журнал событий", "SectionTitle"), Row(search, components),
            list);
    }
    private TextBox TelegramPortInput()
    {
        var port = Input("Например, 1443", () => Model.TelegramPortInput, value => Model.TelegramPortInput = value);
        port.Header = "Порт · от 1 до 65535";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(port, "Порт Telegram-прокси от 1 до 65535");
        return port;
    }
    private FrameworkElement Settings()
    {
        var theme = new ComboBox { ItemsSource = new[] { "Как в Windows", "Светлая", "Тёмная" }, SelectedIndex = (int)_root.RequestedTheme, MinWidth = 180 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(theme, "Тема приложения");
        theme.SelectionChanged += (_, _) => { _root.RequestedTheme = (ElementTheme)theme.SelectedIndex;SaveTheme(_root.RequestedTheme); };
        return Page("Настройки", "Внешний вид и поведение SOL",
            Text("Внешний вид", "SectionTitle"),
            Panel(Row(Label("Тема приложения", "Системная тема учитывает настройки Windows"), theme)),
            Text("Подключение и правила", "SectionTitle"),
            Panel(Stack(Check("Менять сервер и правила при включённом VPN", () => Model.AllowLiveConfiguration, value => Model.AllowLiveConfiguration = value),
                Text("Изменения применяются переподключением VPN. Если выключить, менять конфигурацию можно только после отключения.", "Caption"))),
            ServerPingSettingsPanel(), ProxyBehaviorSettings(), AutoBehaviorSettings(),
            Text("Подписки", "SectionTitle"), SubscriptionBehaviorSettings(),
            Text("Приложение", "SectionTitle"),
            Panel(Row(Label(Model.IsDemo ? "Демонстрационные данные" : "Данные приложения", Model.IsDemo ? "Изменения этого режима хранятся только в памяти." : "Настройки, подписки и правила защищены учётной записью Windows."), Command("Открыть папку", Model.OpenDataCommand))),
            Panel(Stack(Text("Работа в трее", "FieldTitle"), Text("Закрытие окна сворачивает SOL в трей и сохраняет соединение. Явный выход останавливает компоненты SOL и восстанавливает собственные настройки сети.", "Caption"),
                Button("Выход и восстановление сети", () => _ = ExitAsync()))), Text("SOL · WinUI 3 · mihomo", "Caption"));
    }
    private ElementTheme LoadTheme() => _foundation.IsDemo ? ElementTheme.Dark : Enum.TryParse<ElementTheme>(_foundation.Model.Preferences.Theme, out var theme) ? theme : ElementTheme.Default;
    private void SaveTheme(ElementTheme theme)
    {
        if (_foundation.IsDemo) return;
        try { _foundation.Model.SavePreferences(_foundation.Model.Preferences with { Theme = theme.ToString() }); }
        catch (Exception error) { Model.ReportOperationError(error); }
    }
}
