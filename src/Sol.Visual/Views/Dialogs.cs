using static Sol.Visual.Shared.UiElements;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Presentation;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private bool _geoIpSelected;
    private ContentDialog? _activeDialog;
    private async Task StrategyDialogAsync()
    {
        var editable = Model.IsDemo || Model.CanEditStrategyArguments;
        var input = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 240, MaxHeight = 380, IsReadOnly = !editable,
            Text = string.Join(Environment.NewLine, Model.StrategyText.Split('\n')) };
        var error = Text(!editable ? "Встроенные аргументы формируются ядром. Для редактирования выберите стратегию каталога." : "Изменения сохраняются отдельной стратегией. Ввод текста не меняет работающий обход.", "Caption");
        var dialog = Dialog("Параметры стратегии", Stack(input, error), "Сохранить копию");
        dialog.IsPrimaryButtonEnabled = editable && Model.CanEditZapret && !_preview;
        dialog.PrimaryButtonClick += (_, e) =>
        {
            try { Model.SaveStrategyArguments(input.Text); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { e.Cancel = true;error.Text = ex.Message; }
        };
        await dialog.ShowAsync();
    }
    private ContentDialog Dialog(string title, UIElement content, string primary = "Сохранить") => _activeDialog = new()
    {
        XamlRoot = _root.XamlRoot, RequestedTheme = _root.RequestedTheme, Title = title,
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 520 },
        PrimaryButtonText = primary, CloseButtonText = "Отмена", DefaultButton = ContentDialogButton.Primary
    };
    private async Task SubscriptionDialogAsync(SubscriptionInfo? existing = null)
    {
        if (!Model.CanConfigure) return;
        var name = new TextBox { Header = "Название", Text = existing?.Name ?? "", PlaceholderText = "Название из подписки", MaxLength = 80 };
        var url = new TextBox { Header = Model.IsDemo ? "HTTPS-ссылка подписки" : "HTTPS-ссылка, URI или конфигурация mihomo", Text = existing?.Url ?? "",
            TextWrapping = Model.IsDemo ? TextWrapping.NoWrap : TextWrapping.Wrap, AcceptsReturn = !Model.IsDemo, MaxHeight = 180, MaxLength = 5 * 1024 * 1024 };
        var error = Text("", "InlineError");error.Visibility = Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(error, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        void ShowError(string message) { error.Style = Style("InlineError");error.Text = message;error.Visibility = Visibility.Visible; }
        var fields = Stack(name, url, error);
        if (!Model.IsDemo) fields.Children.Insert(2, Button("Открыть файл конфигурации…", async () =>
        {
            try
            {
                var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(AppWindow.Id);
                foreach (var extension in new[] { ".yaml", ".yml", ".json", ".txt" }) picker.FileTypeFilter.Add(extension);
                var file = await picker.PickSingleFileAsync();
                if (file is null) return;
                url.Text = await Infrastructure.SelectedTextFiles.ReadAsync(file.Path, 5 * 1024 * 1024, 5 * 1024 * 1024);
                if (string.IsNullOrWhiteSpace(name.Text)) name.Text = System.IO.Path.GetFileNameWithoutExtension(file.Path)[..Math.Min(80, System.IO.Path.GetFileNameWithoutExtension(file.Path).Length)];
            }
            catch (Exception) { ShowError("Не удалось открыть файл конфигурации."); }
        }));fields.Width = Math.Clamp(_root.XamlRoot.Size.Width - 96, 240, 420);
        var dialog = Dialog(existing == null ? "Добавить подписку" : "Изменить подписку", fields, "Загрузить и сохранить");
        dialog.IsPrimaryButtonEnabled = !_preview;
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            e.Cancel = true;
            try { if (string.IsNullOrWhiteSpace(url.Text) || (Model.IsDemo && !Uri.TryCreate(url.Text, UriKind.Absolute, out var parsedSubscriptionUri))) throw new InvalidOperationException("Введите ссылку или конфигурацию."); }
            catch (Exception ex) when (ex is InvalidOperationException or UriFormatException or ArgumentException) { ShowError(ex.Message);return; }
            var deferral = e.GetDeferral();dialog.IsPrimaryButtonEnabled = false;dialog.IsSecondaryButtonEnabled = false;dialog.CloseButtonText = "";name.IsEnabled = url.IsEnabled = false;
            try
            {
                error.Style = Style("Caption");error.Text = "Загружаем подписку…";error.Visibility = Visibility.Visible;
                if (existing == null) await Model.ImportAsync(url.Text, name.Text);else await Model.UpdateSubscriptionAsync(existing, url.Text, name.Text);
                url.Text = "";e.Cancel = false;
            }
            catch (Exception ex) { ShowError(ex is InvalidOperationException or ArgumentException ? ex.Message : "Не удалось сохранить подписку. Прежние данные сохранены."); }
            finally { dialog.IsPrimaryButtonEnabled = true;dialog.CloseButtonText = "Отмена";name.IsEnabled = url.IsEnabled = true;deferral.Complete(); }
        };
        await dialog.ShowAsync();url.Text = "";
    }
    private async Task RuleDialogAsync(SiteRule? existing = null)
    {
        if (!Model.CanEditRules) return;
        if (existing is not null && Model.IsNativeRule(existing.Id)) { ShowRulesYamlEditor();return; }
        var draft = new RuleEditorModel(existing);
        var actions = draft.ActionChoices.Concat(Model.GroupRuleActions(existing?.Direction)).ToArray();
        var action = new ComboBox { Header = "Действие", ItemsSource = actions, SelectedItem = actions.FirstOrDefault(a => a.Value == existing?.Direction) ?? draft.Action, HorizontalAlignment = HorizontalAlignment.Stretch };
        var combined = new CheckBox { Content = "Использовать также zapret", IsChecked = existing?.UseZapret == true || existing?.Direction == "vpn-zapret" };
        var combinedHint = Text("", "Caption");
        var conditions = new StackPanel { Spacing = 12 };
        var error = Text("", "Caption");
        var editors = new List<(RuleConditionDraft Draft, ComboBox Kind, AutoSuggestBox Value)>();
        bool DpiAction() => action.SelectedItem is RuleActionChoice selected && ZapretRuleTargets.IsDpiAction(selected.Value);
        void RefreshKinds()
        {
            var canCombine = action.SelectedItem is RuleActionChoice target && (target.Value == "vpn" || target.Value.StartsWith("group:", StringComparison.Ordinal));
            combined.Visibility = combinedHint.Visibility = canCombine ? Visibility.Visible : Visibility.Collapsed;
            combinedHint.Text = combined.IsChecked == true
                ? "Используется выбранное назначение или zapret — по приоритету из настроек и включённым компонентам. IP, процессы и сложные условия остаются в VPN."
                : "Галочка добавляет совместную работу с zapret к выбранному прокси, группе или серверу.";
            foreach (var editor in editors)
            {
                foreach (var item in editor.Kind.Items.Cast<ComboBoxItem>())
                {
                    var choice = (RuleKindChoice)item.Tag;
                    item.IsEnabled = !DpiAction() || choice.Kind is RuleValueKind.Domain or RuleValueKind.FullDomain or RuleValueKind.Geosite or RuleValueKind.CustomGeosite;
                    if (!item.IsEnabled) ToolTipService.SetToolTip(item, "Это условие не поддерживается действием ZAPRET.");
                }
            }
            error.Text = DpiAction() ? "Доступны домены, точные имена и совместимые наборы. zapret2 нужно включить отдельно." : "Домены, IP и процессы создавайте отдельными правилами.";
        }
        void AddCondition(RuleConditionDraft condition)
        {
            condition.CustomSuggestions = Model.DomainSets.Select(s => s.Name).Order().ToArray();
            var kind = new ComboBox { Header = "Тип условия", HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var choice in RuleConditionDraft.Choices)
            {
                var item = new ComboBoxItem { Content = choice.Label, Tag = choice };kind.Items.Add(item);
                if (choice.Kind == condition.SelectedKind.Kind) kind.SelectedItem = item;
            }
            var value = new AutoSuggestBox { Header = "Значение", Text = condition.Value, PlaceholderText = condition.Example };
            var hint = Text(condition.Hint, "Caption");
            value.TextChanged += (_, e) =>
            {
                condition.Value = value.Text;
                if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                    value.ItemsSource = condition.Suggestions.Where(s => s.Contains(value.Text, StringComparison.OrdinalIgnoreCase)).Take(100).ToArray();
            };
            value.SuggestionChosen += (_, e) => { value.Text = e.SelectedItem.ToString() ?? "";condition.Value = value.Text; };
            kind.SelectionChanged += (_, _) =>
            {
                if (kind.SelectedItem is ComboBoxItem { Tag: RuleKindChoice choice })
                { condition.SelectedKind = choice;value.PlaceholderText = choice.Example;hint.Text = condition.Hint;value.ItemsSource = condition.Suggestions.Take(100).ToArray(); }
            };
            var group = Stack(kind, value, hint);
            conditions.Children.Add(group);editors.Add((condition, kind, value));RefreshKinds();
        }
        AddCondition(draft.Conditions[0]);
        action.SelectionChanged += (_, _) => RefreshKinds();
        combined.Checked += (_, _) => RefreshKinds();combined.Unchecked += (_, _) => RefreshKinds();
        var body = Stack(action, combined, combinedHint, conditions, error);body.MinWidth = 300;
        if (draft.HasLegacyConditions)
        {
            var legacy = new ComboBox { Header = "Условие для редактирования", ItemsSource = draft.Conditions, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
            legacy.SelectionChanged += (_, _) => { conditions.Children.Clear();editors.Clear();AddCondition((RuleConditionDraft)legacy.SelectedItem); };
            body.Children.Insert(0, legacy);
            body.Children.Insert(1, Text(existing?.Origin == RuleOrigin.Subscription
                ? "Это правило подписки содержит несколько условий. Для изменения создайте отдельное правило."
                : "При сохранении остальные условия станут отдельными правилами с прежним действием и приоритетом.", "Caption"));
        }
        var dialog = Dialog(draft.Title, body);
        dialog.IsPrimaryButtonEnabled = !_preview && !(draft.HasLegacyConditions && existing?.Origin == RuleOrigin.Subscription);
        dialog.PrimaryButtonClick += (_, e) =>
        {
            try
            {
                var values = editors.Select(editor => (editor.Draft.SelectedKind.Kind, editor.Value.Text)).ToArray();
                Model.SaveSingleConditionRule(existing?.Id, values[0].Kind, values[0].Text, ((RuleActionChoice)action.SelectedItem).Value, draft.Conditions.IndexOf(editors[0].Draft), combined.Visibility == Visibility.Visible && combined.IsChecked == true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { e.Cancel = true;error.Text = ex.Message; }
        };
        var reset = false;
        if (draft.CanReset && !_preview)
        {
            dialog.SecondaryButtonText = draft.ResetLabel;
            dialog.SecondaryButtonClick += (_, _) => reset = true;
        }
        await dialog.ShowAsync();
        if (reset && existing != null && await ConfirmAsync("Вернуть исходное правило?", "Локальные изменения этого правила будут сброшены.")) Model.ResetEditableRule(existing.Id);
    }
    private async Task DomainDialogAsync(CustomDomainSet? existing = null, string initialName = "", string[]? initialDomains = null)
    {
        if (!Model.CanEditRules) return;
        var root = new TextBox { Header = "Домен / имя набора", Text = existing?.Name ?? initialName, IsReadOnly = existing != null, PlaceholderText = "example.org" };
        var domains = new TextBox { Header = "Домены по одному в строке (full: для точного имени)", Text = string.Join(Environment.NewLine, (existing?.Domains ?? initialDomains ?? []).Select(d => RuleValues.Decode(d).Kind == RuleValueKind.FullDomain ? d : RuleValues.Decode(d).Value)), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 200, MaxHeight = 300 };
        var status = Text("Можно добавить собственные домены и CDN.", "Caption");
        CancellationTokenSource? search = null;
        Button? find = null;
        find = Button("Найти поддомены через crt.sh", async () =>
        {
            if (search != null) { search.Cancel();return; }
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));search = cts;
            find!.Content = "Остановить поиск";root.IsEnabled = false;domains.IsReadOnly = true;
            try
            {
                status.Text = "Ищем поддомены в сертификатах…";
                var found = Model.IsDemo ? new[] { "cdn." + root.Text, "api." + root.Text, "static." + root.Text }
                    : await Model.DiscoverDomainsAsync(root.Text, cts.Token);
                domains.Text = string.Join(Environment.NewLine, found);
                status.Text = $"Найдено: {found.Length}. Проверьте список перед сохранением.";
            }
            catch (OperationCanceledException) { status.Text = "Поиск остановлен или истекло время ожидания. Введённый список сохранён."; }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or System.Text.Json.JsonException or IOException) { status.Text = "Поиск недоступен. Можно заполнить список вручную."; }
            finally { search = null;find.Content = "Найти поддомены через crt.sh";root.IsEnabled = true;domains.IsReadOnly = false; }
        });
        var dialog = Dialog(existing == null ? "Новый набор доменов" : "Редактировать набор", Stack(root, find, domains, status));
        dialog.IsPrimaryButtonEnabled = !_preview;find.IsEnabled = !_preview && Model.CanDiscoverDomains;
        dialog.Closing += (_, _) => search?.Cancel();
        dialog.PrimaryButtonClick += (_, e) =>
        {
            try
            {
                if (search != null) throw new InvalidOperationException("Остановите поиск перед сохранением.");
                var set = CustomDomainSets.Create(root.Text, domains.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                if (existing == null && Model.DomainSets.Any(s => s.Name == set.Name)) throw new InvalidOperationException("Набор уже существует. Откройте его для редактирования.");
                Model.SaveDomainSet(set.Name, set.Domains);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException or System.Security.Cryptography.CryptographicException) { e.Cancel = true;status.Text = ex is InvalidOperationException or InvalidDataException or ArgumentException ? ex.Message : "Не удалось сохранить набор."; }
        };
        await dialog.ShowAsync();RefreshPage();
    }
    private FrameworkElement Domains()
    {
        var tabs = Tabs(["Свои наборы", "GEOSITE / GEOIP"], _domainsTab, tab => { _domainsTab = tab;RefreshPage(); });
        if (_domainsTab == "Свои наборы")
        {
            var sets = List(Model.DomainSets, o =>
            {
                var set = (CustomDomainSet)o;
                return Row(Label(set.Name, $"{set.Domains.Length} доменов"), Actions(Button("Изменить", () => _ = DomainDialogAsync(set)), Button("Удалить", async () =>
                {
                    if (!await ConfirmAsync("Удалить набор?", "Удаление возможно, если набор не используется в правилах.")) return;
                    try { Model.DeleteDomainSet(set.Name);RefreshPage(); }
                    catch (InvalidOperationException ex) { await new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = _root.RequestedTheme, Title = "Набор сохранён", Content = Text(ex.Message), CloseButtonText = "Закрыть" }.ShowAsync(); }
                })));
            });
            return Page("Домены и наборы", "Общие доменные списки для нескольких правил", tabs, Button("Создать набор", () => _ = DomainDialogAsync(), true), sets,
                Text(Model.DomainSets.Count == 0 ? "Своих наборов пока нет. Создайте список вручную или найдите поддомены через crt.sh." : "Наборы, используемые правилами, защищены от удаления.", "Caption"));
        }
        var type = new ComboBox { ItemsSource = new[] { "GEOSITE", "GEOIP" }, SelectedIndex = _geoIpSelected ? 1 : 0 };
        var query = new TextBox { PlaceholderText = "Поиск по имени набора" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(type, "Тип географической базы");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(query, "Поиск по имени набора");
        var tags = new System.Collections.ObjectModel.ObservableCollection<string>();
        var status = Text("", "Caption");
        var lifetime = new CancellationTokenSource();
        _pageCleanup.Add(() => { lifetime.Cancel();lifetime.Dispose(); });
        IReadOnlyList<string> known = Model.IsDemo ? DemoCatalog.Tags : [];
        var generation = 0;
        var loading = false;var available = false;var sourceStatus = "";
        Button? refresh = null;
        async Task ShowTagAsync(string tag)
        {
            string[] extracted = [];
            var content = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 280, MaxHeight = 460 };
            var note = Text("", "Caption");
            if (type.SelectedIndex == 0)
            {
                try
                {
                    var domains = Model.IsDemo ? DemoCatalog.Domains(tag).Select(d => new Sol.Core.Routing.GeoDomainEntry(d.Type, d.Value)).ToArray()
                        : (await Model.GeoDomainsAsync(tag, lifetime.Token)).ToArray();
                    content.Text = string.Join(Environment.NewLine, domains.Select(d => (d.Type switch { 2 => "domain:", 3 => "full:", 1 => "regexp:", _ => "keyword:" }) + d.Value));
                    extracted = domains.Where(d => d.Type is 2 or 3).Select(d => (d.Type == 3 ? "full:" : "domain:") + d.Value).ToArray();
                    note.Text = $"Можно извлечь: {extracted.Length}. Пропущены regexp/keyword и другие несовместимые записи: {domains.Length - extracted.Length}.";
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or HttpRequestException) { content.Text = ex.Message; }
            }
            else content.Text = "IP-набор «" + tag + "» из geoip.dat доступен в редакторе правил VPN. Это IP-условие, его нельзя использовать для zapret2.";
            var dialog = new ContentDialog { XamlRoot = _root.XamlRoot, RequestedTheme = _root.RequestedTheme, Title = tag, Content = Stack(content, note), CloseButtonText = "Закрыть", PrimaryButtonText = extracted.Length > 0 ? "Извлечь в свой набор" : "" };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) await DomainDialogAsync(initialName: tag + ".geosite", initialDomains: extracted);
        }
        void Filter()
        {
            try
            {
                tags.Clear();foreach (var tag in known.Where(t => t.Contains(query.Text, StringComparison.OrdinalIgnoreCase))) tags.Add(tag);
                if (!loading && available) status.Text = sourceStatus + $" Наборов: {tags.Count}. Источник: MetaCubeX/meta-rules-dat.";
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { status.Text = ex.Message; }
        }
        async Task LoadAsync(bool update)
        {
            var current = ++generation;
            loading = true;if (refresh is not null) refresh.IsEnabled = false;
            status.Text = update ? "Скачиваем и проверяем обновление базы…" : "Читаем и проверяем сохранённую базу с диска…";
            try
            {
                var loaded = Model.IsDemo ? DemoCatalog.Tags : update ? await Model.GeoTagsAsync(type.SelectedIndex == 1, true, lifetime.Token)
                    : await Model.CachedGeoTagsAsync(type.SelectedIndex == 1, lifetime.Token);
                if (current != generation || lifetime.IsCancellationRequested) return;
                available = loaded is not null;known = loaded ?? [];loading = false;
                if (refresh is not null) refresh.Content = available ? "Обновить базу" : "Скачать базу";
                sourceStatus = update ? "База скачана и сохранена." : "Открыта сохранённая база.";
                Filter();
                if (!available) status.Text = "Сохранённая база отсутствует или не прошла проверку. Нажмите «Скачать базу».";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or HttpRequestException or System.Text.Json.JsonException)
            { if (current == generation && !lifetime.IsCancellationRequested) status.Text = (update ? "Не удалось обновить базу. " : "Не удалось прочитать сохранённую базу. ") + ex.Message; }
            finally { if (current == generation && !lifetime.IsCancellationRequested) { loading = false;if (refresh is not null) refresh.IsEnabled = !_preview; } }
        }
        query.TextChanged += (_, _) => Filter();type.SelectionChanged += (_, _) => { _geoIpSelected = type.SelectedIndex == 1;known = [];available = false;tags.Clear();_ = LoadAsync(false); };
        refresh = Button("Скачать / обновить базу", () => _ = LoadAsync(true));
        var page = Page("Домены и наборы", "Состав локальных файлов geosite.dat и geoip.dat", tabs, Actions(type, refresh),
            query, status,
            List(tags, o => Row(Text((string)o), Button("Просмотр", () => _ = ShowTagAsync((string)o)))),
            Text("Для zapret2 извлекаются обычные домены и точные имена. Неподдерживаемые условия проверяются по фактическому составу набора.", "Caption"));
        var opened = false;page.Loaded += (_, _) => { if (!opened) { opened = true;_ = LoadAsync(false); } };return page;
    }
}
