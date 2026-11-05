using static Sol.Visual.Shared.UiElements;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Sol.Core.Profiles;
using Sol.Presentation;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private readonly Dictionary<string, bool> _expandedProxyGroups = [];
    private readonly Dictionary<string, string> _proxyGroupSearches = [];
    private readonly Dictionary<string, Expander> _visibleProxyGroups = [];

    private FrameworkElement GroupsView(FrameworkElement tabs)
    {
        var cards = new StackPanel { Name = "ProxyGroupsList", Spacing = 10 };
        var search = Input("Поиск серверов и групп", () => Model.Search, value => Model.Search = value);
        var pingAll = Button("Проверить задержку", async () => { if (!_preview) await Model.CheckServerPingsAsync(Model.ScopedProfiles.Select(p => p.Id).ToArray()); });
        Watch(() => { pingAll.Content = Model.IsPingingServers ? "Остановить проверку" : "Проверить задержку";pingAll.IsEnabled = !_preview && Model.ScopedProfiles.Length > 0; });
        var toolbar = Actions(Check("Избранное", () => Model.FavoritesOnly, value => Model.FavoritesOnly = value), pingAll,
            Button("Добавить подписку", () => _ = SubscriptionDialogAsync()));
        var subscription = new ComboBox { ItemsSource = Model.Subscriptions, DisplayMemberPath = "Name", PlaceholderText = "Выберите подписку или файл", HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(subscription, "Выбранная подписка или файл");
        var syncing = false;
        subscription.SelectionChanged += (_, _) => { if (!syncing && subscription.SelectedItem is SubscriptionInfo source) Model.SelectedSubscriptionId = source.Id; };
        Watch(() =>
        {
            syncing = true;subscription.SelectedItem = Model.Subscriptions.FirstOrDefault(s => s.Id == Model.SelectedSubscriptionId);syncing = false;
            subscription.Visibility = Model.MergeSubscriptions ? Visibility.Collapsed : Visibility.Visible;subscription.IsEnabled = !_preview && !Model.IsBusy && Model.Subscriptions.Count > 0;
        });
        var sources = Stack(subscription, Live(() => Model.MergeSubscriptions ? "Объединённый список всех подписок и файлов" : "", "Caption"));
        sources.Spacing = 0;
        string? structure = null;
        void Rebuild()
        {
            // Selections and latency update existing controls; only membership changes replace cards.
            var profiles = Model.ScopedProfiles;var imported = Model.ScopedProxyGroups;
            var next = Model.MergeSubscriptions + ":" + Model.SelectedSubscriptionId + "\n" + string.Join('\n', profiles.Select(p => p.Id + ":" + p.Name).Concat(imported.Select(g => g.Id + ":" + g.Name + ":" + g.Kind + ":" + g.SourceKind + ":" + string.Join('|', g.Members))));
            if (next == structure) return;
            structure = next;cards.Children.Clear();_visibleProxyGroups.Clear();
            if (profiles.Length == 0 && imported.Length == 0) { cards.Children.Add(Text("Добавьте подписку или импортируйте конфигурацию, чтобы увидеть серверы.", "Caption"));return; }
            if (imported.Length == 0) cards.Children.Add(ProxyGroupCard(null, true, profiles.Select(p => p.Id).ToArray()));
            foreach (var group in imported)
                cards.Children.Add(ProxyGroupCard(group.Id, group.Id == Model.SelectedGroupId || group == imported.First()));
            if (imported.Length > 0)
            {
                var assigned = imported.SelectMany(g => Model.GroupProfileIds(g.Id)).ToHashSet();
                var remaining = profiles.Where(p => !assigned.Contains(p.Id)).Select(p => p.Id).ToArray();
                if (remaining.Length > 0) cards.Children.Add(ProxyGroupCard(null, false, remaining, "Другие серверы"));
            }
        }
        Watch(Rebuild);
        var noResults = Live(() => (Model.Search.Length > 0 || Model.FavoritesOnly) &&
            !Model.ScopedProfiles.Any(p => p.Name.Contains(Model.Search, StringComparison.OrdinalIgnoreCase) && (!Model.FavoritesOnly || Model.IsServerFavorite(p.Id))) &&
            !Model.ScopedProxyGroups.Any(g => g.Name.Contains(Model.Search, StringComparison.OrdinalIgnoreCase) && (!Model.FavoritesOnly || Model.GroupProfileIds(g.Id).Any(Model.IsServerFavorite)))
            ? "Ничего не найдено. Измените запрос или фильтр." : "", "Caption");
        var page = Page("Серверы", "", tabs, sources, search, toolbar, cards, noResults, Live(() => Model.ProxyRuntimeStatus, "Caption"));
        // Poll only while this page is visible. Requests read localhost API and never start capture.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        CancellationTokenSource? polling = null;
        async void ReadRuntime(object? _, object? args)
        { if (polling is not null) await Model.RefreshProxyRuntimeAsync(polling.Token); }
        timer.Tick += ReadRuntime;
        page.Loaded += (_, _) => { polling = new();timer.Start();ReadRuntime(null, null); };
        page.Unloaded += (_, _) => { timer.Stop();polling?.Cancel();polling?.Dispose();polling = null; };
        _pageCleanup.Add(() => { timer.Stop();polling?.Cancel(); });
        return page;
    }

    private Expander ProxyGroupCard(string? id, bool expanded, string[]? standaloneMembers = null, string? standaloneTitle = null)
    {
        var key = id ?? "$root";
        ProxyGroup? Group() => Model.ProxyGroups.FirstOrDefault(g => g.Id == id);
        var title = Text("", "FieldTitle");title.FontSize = 18;title.TextWrapping = TextWrapping.NoWrap;title.TextTrimming = TextTrimming.CharacterEllipsis;
        var badge = Text("", "Caption");badge.FontSize = 10;
        var type = new Border { Style = Style("RuleBadge"), Child = badge, Padding = new(5, 1, 5, 1), CornerRadius = new(3), VerticalAlignment = VerticalAlignment.Center };
        var titles = new Grid { ColumnSpacing = 8 };
        titles.ColumnDefinitions.Add(new() { Width = GridLength.Auto });titles.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        title.MaxWidth = 200;
        titles.Children.Add(title);titles.Children.Add(type);Grid.SetColumn(type, 1);
        var current = Text("", "Caption");current.TextWrapping = TextWrapping.NoWrap;current.TextTrimming = TextTrimming.CharacterEllipsis;
        var text = Stack(titles, current);text.Spacing = 2;text.VerticalAlignment = VerticalAlignment.Center;
        text.SizeChanged += (_, e) => title.MaxWidth = Math.Max(0, e.NewSize.Width - (type.Visibility == Visibility.Visible ? type.ActualWidth + 8 : 0));
        var glyph = new FontIcon { Glyph = "\uE8AB", FontSize = 17, Style = Style("PingSelectionIcon") };
        var icon = new Border { Style = Style("ShieldSurface"), Width = 36, Height = 36, Child = glyph, VerticalAlignment = VerticalAlignment.Center };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        Button Icon(string symbol, string hint, Action action)
        {
            var button = Button("", action);button.Content = new FontIcon { Glyph = symbol, FontSize = 14 };
            button.Style = Style("SubtleButtonStyle");button.Padding = new(8);button.MinWidth = 32;button.MinHeight = 32;
            ToolTipService.SetToolTip(button, hint);AutomationProperties.SetName(button, hint);return button;
        }
        var filter = new TextBox { PlaceholderText = "Поиск в группе", Text = _proxyGroupSearches.GetValueOrDefault(key, ""), Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(filter, "Поиск в группе " + (Group()?.Name ?? "VPN"));
        var body = new StackPanel { Spacing = 8 };
        var tiles = new ProxyTilesPanel();
        var empty = Text("Ничего не найдено", "Caption");
        var more = Button("Показать ещё", () => { });
        var shown = 60;string? rendered = null;string? filters = null;
        var members = standaloneMembers ?? Group()?.Members ?? Model.Profiles.Select(p => p.Id).ToArray();
        var expander = new Expander { Name = id is null ? "RootProxyGroup" : "Group_" + id,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = _expandedProxyGroups.GetValueOrDefault(key, expanded), CornerRadius = new(12), Content = body };
        _visibleProxyGroups[key] = expander;
        void RenderMembers(bool force = false)
        {
            var group = Group();
            var query = filter.Text.Trim();var global = Model.Search.Trim();
            var nextFilters = query + "\n" + global + "\n" + Model.SelectedSubscriptionId + ":" + shown + ":" +
                (Model.FavoritesOnly ? string.Join('|', Model.Profiles.Where(p => Model.IsServerFavorite(p.Id)).Select(p => p.Id)) : "all");
            if (!force && filters == nextFilters) return;
            filters = nextFilters;
            var scope = !Model.MergeSubscriptions ? Model.ScopedProfiles.Select(p => p.Id).ToHashSet() : null;
            bool Match(string member) => (query.Length == 0 || Model.TargetName(member).Contains(query, StringComparison.OrdinalIgnoreCase)) &&
                (global.Length == 0 || Model.TargetName(member).Contains(global, StringComparison.OrdinalIgnoreCase) || (group?.Name ?? "VPN").Contains(global, StringComparison.OrdinalIgnoreCase)) &&
                (scope is null || scope.Contains(member) || member is "DIRECT" or "REJECT" || Model.GroupProfileIds(member).Any(scope.Contains)) &&
                (!Model.FavoritesOnly || Model.IsServerFavorite(member) || Model.ProxyGroups.Any(g => g.Id == member && Model.GroupProfileIds(g.Id).Any(Model.IsServerFavorite)));
            var matches = members.Where(Match).ToArray();
            expander.Visibility = matches.Length == 0 && (global.Length > 0 || Model.FavoritesOnly || scope is not null) ? Visibility.Collapsed : Visibility.Visible;
            if (matches.Length > 0 && global.Length > 0) expander.IsExpanded = true;
            var signature = string.Join('|', matches.Take(shown)) + ":" + shown + ":" + group?.Kind;
            if (!force && rendered == signature) return;
            rendered = signature;tiles.Children.Clear();
            foreach (var member in matches.Take(shown)) tiles.Children.Add(ProxyMemberTile(id, member, group is null || group.Kind == ProxyGroupKind.Select));
            empty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            more.Visibility = matches.Length > shown ? Visibility.Visible : Visibility.Collapsed;
            more.Content = $"Показать ещё · {matches.Length - Math.Min(shown, matches.Length)}";
        }
        filter.TextChanged += (_, _) => { _proxyGroupSearches[key] = filter.Text;shown = 60;RenderMembers(); };
        more.Click += (_, _) => { shown += 60;RenderMembers(); };
        controls.Children.Add(Icon("\uE721", "Поиск в группе", () => { filter.Visibility = filter.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;expander.IsExpanded = true;if (filter.Visibility == Visibility.Visible) filter.Focus(FocusState.Programmatic); }));
        Button? use = null;
        if (id is not null)
        {
            use = Icon("\uE81D", "Использовать группу для VPN", async () =>
            { try { await Model.ChooseProxyGroupAsync(id); } catch (Exception error) { Model.ReportOperationError(error); } });
            controls.Children.Add(use);
        }
        var ping = Icon("\uE9D9", "Проверить задержку серверов группы", async () => { if (!_preview) await Model.CheckServerPingsAsync(id is null ? standaloneMembers ?? Model.ScopedProfiles.Select(p => p.Id).ToArray() : Model.GroupProfileIds(id)); });
        controls.Children.Add(ping);
        if (id is not null)
        {
            var menu = new MenuFlyout();
            var modes = new MenuFlyoutSubItem { Text = "Режим группы" };
            foreach (var kind in Enum.GetValues<ProxyGroupKind>())
            {
                var mode = new MenuFlyoutItem { Text = GroupKindName(kind) };
                mode.Click += async (_, _) => { try { await Model.SetProxyGroupKindAsync(id, kind); } catch (Exception error) { Model.ReportOperationError(error); } };
                modes.Items.Add(mode);
            }
            if (Group()?.SourceKind is not null)
            {
                var reset = new MenuFlyoutItem { Text = "Использовать режим подписки" };
                reset.Click += async (_, _) => { try { await Model.SetProxyGroupKindAsync(id, null); } catch (Exception error) { Model.ReportOperationError(error); } };
                modes.Items.Add(reset);
            }
            menu.Items.Add(modes);
            if (Group()?.SubscriptionId is null)
            {
                var delete = new MenuFlyoutItem { Text = "Удалить группу" };
                delete.Click += async (_, _) =>
                {
                    if (!await ConfirmAsync("Удалить группу?", "Серверы останутся в каталоге.")) return;
                    try { await Model.DeleteProxyGroupAsync(id); } catch (Exception error) { Model.ReportOperationError(error); }
                };
                menu.Items.Add(delete);
            }
            var options = Icon("\uE712", "Действия с группой", () => { });options.Flyout = menu;controls.Children.Add(options);
            WatchElement(options, Model, () => options.IsEnabled = !_preview && Model.CanConfigure);
        }
        var header = new Grid { ColumnSpacing = 12, MinHeight = 50, HorizontalAlignment = HorizontalAlignment.Stretch };
        header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });header.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.Children.Add(icon);header.Children.Add(text);Grid.SetColumn(text, 1);header.Children.Add(controls);Grid.SetColumn(controls, 2);
        expander.Header = header;
        // Native Expander headers measure content at its desired width; stretch it into the available header slot.
        expander.SizeChanged += (_, e) => { header.Width = Math.Max(0, e.NewSize.Width - 82);var compact = e.NewSize.Width < 450;icon.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;type.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;header.ColumnSpacing = compact ? 4 : 12; };
        body.Children.Add(filter);body.Children.Add(tiles);body.Children.Add(empty);body.Children.Add(more);
        expander.Expanding += (_, _) => { _expandedProxyGroups[key] = true;RenderMembers(); };
        expander.Collapsed += (_, _) => _expandedProxyGroups[key] = false;
        WatchElement(expander, Model, () =>
        {
            var group = Group();
            title.Text = group?.Name ?? standaloneTitle ?? "PROXY";
            badge.Text = group?.Kind switch { ProxyGroupKind.UrlTest => "URL TEST", ProxyGroupKind.Fallback => "FALLBACK", ProxyGroupKind.LoadBalance => "LOAD BALANCE", _ => "SELECTOR" };
            glyph.Glyph = group?.Kind == ProxyGroupKind.Select || group is null ? "\uE8AB" : "\uE945";
            current.Text = standaloneMembers is not null && !standaloneMembers.Contains(Model.CurrentGroupMember(null) ?? "") ? $"Серверов: {standaloneMembers.Length}" : Model.GroupCurrentLabel(id);
            if (Model.MergeSubscriptions && group?.SubscriptionId is { } origin) current.Text = Model.Subscriptions.FirstOrDefault(s => s.Id == origin)?.Name + " · " + current.Text;
            ToolTipService.SetToolTip(text, title.Text + "\n" + current.Text + (group?.SubscriptionId is { } source ? "\n" + Model.Subscriptions.FirstOrDefault(s => s.Id == source)?.Name : ""));
            if (use is not null) { use.IsEnabled = !_preview && Model.CanConfigure;((FontIcon)use.Content).Glyph = Model.SelectedGroupId == id ? "\uE73E" : "\uE81D"; }
            ping.IsEnabled = !_preview && (!Model.IsPingingServers || id is null);
            if (expander.IsExpanded || Model.Search.Length > 0 || Model.FavoritesOnly || Model.SelectedSubscriptionId is not null || filters is not null) RenderMembers();
        });
        if (expander.IsExpanded) RenderMembers();
        return expander;
    }

    private FrameworkElement ProxyMemberTile(string? groupId, string memberId, bool selectable)
    {
        ProxyGroup? ChildGroup() => Model.ProxyGroups.FirstOrDefault(g => g.Id == memberId);
        var name = Text(Model.TargetName(memberId));name.FontSize = 13;name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        name.TextWrapping = TextWrapping.NoWrap;name.TextTrimming = TextTrimming.CharacterEllipsis;
        var detail = Text("", "Caption");detail.FontSize = 11;detail.TextWrapping = TextWrapping.NoWrap;detail.TextTrimming = TextTrimming.CharacterEllipsis;
        var labels = Stack(name, detail);labels.Spacing = 1;labels.VerticalAlignment = VerticalAlignment.Center;
        var content = new Grid();
        content.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        var surface = new Border { Name = "ProxyMemberSurface", Tag = (groupId ?? "$root") + ":" + memberId, Child = content };
        Button? choose = null;
        if (selectable || ChildGroup() is not null)
        {
            choose = Button("", async () =>
            {
                if (!selectable) { RevealProxyGroup(memberId);return; }
                try
                {
                    if (groupId is not null)
                    {
                        await Model.ChooseGroupMemberAsync(groupId, memberId);
                        if (Model.ProxyGroups.FirstOrDefault(g => g.Id == groupId)?.Name.Equals("PROXY", StringComparison.OrdinalIgnoreCase) == true && Model.SelectedGroupId != groupId)
                            await Model.ChooseProxyGroupAsync(groupId);
                    }
                    else if (ChildGroup() is not null) await Model.ChooseProxyGroupAsync(memberId);
                    else if (Model.Profiles.FirstOrDefault(p => p.Id == memberId) is { } profile)
                    { Model.ChooseCommand.Execute(profile);await Model.ChooseCommand.Execution; }
                    if (ChildGroup() is not null) RevealProxyGroup(memberId);
                }
                catch (Exception error) { Model.ReportOperationError(error); }
            });
            choose.Name = "ProxyMemberTile";choose.Tag = surface.Tag;choose.Style = Style("SubtleButtonStyle");
            choose.Padding = new(14, 4, 2, 4);choose.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            choose.HorizontalAlignment = HorizontalAlignment.Stretch;choose.VerticalAlignment = VerticalAlignment.Stretch;choose.Content = labels;content.Children.Add(choose);
        }
        else { labels.Margin = new(14, 4, 2, 4);content.Children.Add(labels); }
        var latency = Text("", "Caption");latency.FontSize = 12;
        var gauge = new FontIcon { Glyph = "\uE9D9", FontSize = 14 };
        var ping = Button("", async () => { if (!_preview) await Model.CheckServerPingsAsync(Model.GroupProfileIds(memberId)); });
        ping.Style = Style("SubtleButtonStyle");ping.Padding = new(8);ping.MinWidth = 36;ping.Margin = new(2, 0, 5, 0);ping.VerticalAlignment = VerticalAlignment.Center;
        content.Children.Add(ping);Grid.SetColumn(ping, 1);
        var menu = new MenuFlyout();
        if (ChildGroup() is not null)
        {
            var show = new MenuFlyoutItem { Text = "Открыть группу" };show.Click += (_, _) => RevealProxyGroup(memberId);menu.Items.Add(show);
        }
        else if (Model.Profiles.FirstOrDefault(p => p.Id == memberId) is { } profile)
        {
            var favorite = new MenuFlyoutItem();
            WatchElement(surface, Model, () => favorite.Text = Model.IsServerFavorite(memberId) ? "Убрать из избранного" : "В избранное");
            favorite.Click += (_, _) => Model.FavoriteCommand.Execute(profile);menu.Items.Add(favorite);
        }
        if (menu.Items.Count > 0) surface.ContextFlyout = menu;
        WatchElement(surface, Model, () =>
        {
            var selected = Model.CurrentGroupMember(groupId) == memberId;var child = ChildGroup();
            surface.Style = Style(selected ? "ProxySelectedMemberSurface" : "ProxyMemberSurface");
            if (choose is not null) choose.IsEnabled = !_preview && (!selectable || Model.CanConfigure);
            name.Text = (Model.IsServerFavorite(memberId) ? "★ " : "") + Model.TargetName(memberId);
            detail.Text = child is not null ? GroupTypeLabel(child.Kind) + " · " + Model.GroupCurrentLabel(memberId) : memberId switch { "DIRECT" => "Напрямую", "REJECT" => "Блокировать", _ => Model.ServerProtocol(memberId) };
            var value = Model.GroupMemberPing(memberId);latency.Text = value.EndsWith(" мс", StringComparison.Ordinal) ? value[..^3] : "Ошибка";
            ping.Content = value == "—" ? gauge : latency;
            ping.Visibility = memberId is "DIRECT" or "REJECT" ? Visibility.Collapsed : Visibility.Visible;
            ping.IsEnabled = !_preview && !Model.IsPingingServers;
            AutomationProperties.SetName(ping, "Проверить задержку: " + Model.TargetName(memberId));
            ToolTipService.SetToolTip(ping, value == "—" ? "Проверить задержку" : value + " · Нажмите, чтобы проверить снова");
            var description = name.Text + ", " + detail.Text + (selected ? ", выбран" : "") + (value != "—" ? ", " + value : "");
            AutomationProperties.SetName(choose ?? (DependencyObject)surface, description);
            ToolTipService.SetToolTip(surface, name.Text + "\n" + detail.Text + (!selectable ? "\nСервер выбирается автоматически" : ""));
        });
        return surface;
    }
    private void RevealProxyGroup(string id)
    {
        if (!_visibleProxyGroups.TryGetValue(id, out var group)) return;
        group.IsExpanded = true;group.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0 });
    }
    private static string GroupTypeLabel(ProxyGroupKind kind) => kind switch
    { ProxyGroupKind.Select => "Selector", ProxyGroupKind.UrlTest => "URLTest", ProxyGroupKind.Fallback => "Fallback", _ => "LoadBalance" };
    private static string GroupKindName(ProxyGroupKind kind) => kind switch
    { ProxyGroupKind.Select => "Ручной выбор", ProxyGroupKind.UrlTest => "Автовыбор по задержке", ProxyGroupKind.Fallback => "Резервирование", _ => "Балансировка подключений" };

}
