using Microsoft.UI.Xaml;
using Sol.Presentation;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private async Task CaptureLiveAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var report = Path.Combine(directory, "result.txt");
        File.WriteAllText(report, "RUNNING");
        try
        {
            if (Model.IsDemo || _foundation.Live is null || _foundation.StartupError is not null)
                throw new InvalidOperationException("Live services were not initialized.");
            if (Model.Profiles.Count != 0) throw new InvalidOperationException("Live QA did not start with an isolated empty catalog.");
            await VerifyDefaultDomainTabsAsync(directory);
            if (Environment.GetCommandLineArgs().Contains("--check-subscription-import"))
            {
                await VerifyProvidedSubscriptionAsync(directory);File.WriteAllText(report, "PASS: actual subscription configuration Add/Save, replacement, deletion and re-add through WinUI; WireGuard RU FAST persisted and displayed in PROXY. Isolated storage, no network capture.");return;
            }
            await CheckAsyncToggleAsync();
            if (Environment.GetCommandLineArgs().Contains("--check-telegram"))
            {
                if (_foundation.Live.Telegram is Sol.Infrastructure.Telegram.TelegramProxyService localTelegram) localTelegram.Verbose = true;
                Model.Page = "telegram";RefreshPage();
                Model.ToggleTelegramCommand.Execute(null);await Model.ToggleTelegramCommand.Execution;
                Model.CheckTelegramChatCommand.Execute(null);await Model.CheckTelegramChatCommand.Execution;
                Model.CheckTelegramMediaCommand.Execute(null);await Model.CheckTelegramMediaCommand.Execution;
                File.WriteAllText(Path.Combine(directory, "telegram-result.txt"), Model.TelegramChatResult + "\n" + Model.TelegramMediaResult + "\n" + string.Join('\n', Model.Events));
                Model.ToggleTelegramCommand.Execute(null);await Model.ToggleTelegramCommand.Execution;
            }
            await Model.ImportAsync("socks5://127.0.0.1:9#Local QA profile", "Local QA");
            await Task.Delay(100);
            var server = Model.Profiles.Single();
            Model.FavoriteCommand.Execute(server);
            await Model.FavoriteCommand.Execution;
            await Task.Delay(100);
            if (!Model.IsServerFavorite(server.Id)) throw new InvalidOperationException("Live favorite was not persisted/projected.");
            Model.SaveSingleConditionRule(null, RuleValueKind.Domain, "example.org", "block");
            await Task.Delay(100);
            if (Model.Rules.Count != 1) throw new InvalidOperationException("Live rule projection missing.");
            var rule = Model.Rules[0];
            rule.Toggle.Execute(null);
            await Task.Delay(100);
            if (Model.Rules[0].Enabled) throw new InvalidOperationException("Live disabled rule was not projected.");
            var yaml = Model.ExportRulesYaml();
            Model.SaveRulesYaml(yaml, yaml, Model.RulesRevision);
            await Task.Delay(100);
            if (Model.Rules.Count != 1 || Model.Rules[0].Enabled) throw new InvalidOperationException("Live YAML roundtrip changed disabled state.");
            Model.SaveDomainSet("QA domains", ["example.org"]);
            await Task.Delay(100);
            if (Model.Presets.Count < 60) throw new InvalidOperationException("Bundled zapret catalogs were not attached.");
            var strategy = Model.Presets.First();
            Model.FavoriteZapretCommand.Execute(strategy.Id);await Model.FavoriteZapretCommand.Execution;
            if (!Model.ZapretFavoriteIds.Contains(strategy.Id)) throw new InvalidOperationException("Strategy favorite was not projected.");
            Model.SelectedZapretPreset = strategy;
            if (!Model.CanEditStrategyArguments) throw new InvalidOperationException("Catalog arguments were not attached.");
            Model.SaveStrategyArguments(Model.StrategyText);
            if (!Model.SelectedZapretPreset.Id.StartsWith("generated.sol.")) throw new InvalidOperationException("Edited strategy was not saved as an independent copy.");
            if (_foundation.Model.Preferences.ZapretPresetId != Model.SelectedZapretPreset.Id) throw new InvalidOperationException("Selected strategy was not persisted.");
            await Model.ImportAsync("proxies:\n- {name: Group first, type: socks5, server: 127.0.0.1, port: 10001}\n- {name: Group second, type: socks5, server: 127.0.0.1, port: 10002}\nproxy-groups:\n- {name: Imported selection, type: select, proxies: [Group first, Group second]}\nrules:\n- DOMAIN-SUFFIX,policy.example,Imported selection\n- MATCH,DIRECT", "QA configuration");
            await Task.Delay(100);
            if (Model.ProxyGroups.Count != 1 || Model.Rules.Count != 3) throw new InvalidOperationException("Imported policy was not projected into groups and rules.");
            var importedGroup = Model.ProxyGroups[0];
            await Model.ChooseGroupMemberAsync(importedGroup.Id, importedGroup.Members[1]);
            await Model.ChooseProxyGroupAsync(importedGroup.Id);
            if (Model.SelectedGroupId != importedGroup.Id || !Model.SelectedName.Contains(importedGroup.Name)) throw new InvalidOperationException("Group selection was not persisted/projected.");
            await VerifySubscriptionScopeAsync(directory, importedGroup.SubscriptionId!);
            await VerifyGroupBrowserAsync(importedGroup.Id);
            await VerifyCombinedRuleDialogAsync(directory);
            await VerifyInlineRuleEditorAsync(directory);
            await VerifyCachedGeoAsync(directory);
            await VerifyUnifiedSettingsAsync(directory);
            await VerifyQuietPagesAsync(directory);
            await VerifyDiagnosticExportAsync(directory);
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                _root.RequestedTheme = theme;
                foreach (var page in new[] { "home", "servers", "rules", "domains", "diagnostics", "settings", "zapret", "telegram" })
                {
                    Model.Page = page;RefreshPage();
                    await CaptureAsync(Path.Combine(directory, $"{theme}-{page}.png"), _root);
                }
                Model.Page = "servers";_serversTab = "Группы";RefreshPage();
                await CaptureAsync(Path.Combine(directory, $"{theme}-groups.png"), _root);
                foreach (var width in new[] { 640, 480 })
                {
                    AppWindow.Resize(new Windows.Graphics.SizeInt32(width, 840));await Task.Delay(100);
                    await CaptureAsync(Path.Combine(directory, $"{theme}-{width}-groups.png"), _root);
                }
                AppWindow.Resize(new Windows.Graphics.SizeInt32(1160, 840));await Task.Delay(100);
                _serversTab = "Серверы";
                var ruleDialog = RuleDialogAsync(Model.GetEditableRule(Model.Rules.First(r => Model.GetEditableRule(r.Id)?.Direction.StartsWith("group:", StringComparison.Ordinal) == true).Id));
                await Task.Delay(200);
                if (_activeDialog is not { IsLoaded: true }) throw new InvalidOperationException("Group target rule dialog was not shown.");
                await CaptureAsync(Path.Combine(directory, $"{theme}-rule-group-dialog.png"), _activeDialog);
                _activeDialog.Hide();await ruleDialog;
            }
            await VerifySubscriptionDeletionAsync(importedGroup.Id, directory);
            await VerifyFullStrategyClearAsync(directory);
            await VerifyRuleSourceContextAsync(directory);
            if (Model.Connected || Model.ZapretEnabled || Model.TelegramProxyRunning)
                throw new InvalidOperationException("Live UI reported a connection that was never established.");
            File.WriteAllText(report, "PASS: isolated protected storage; import, favorites, rules, disabled YAML roundtrip, domains, zapret catalogs and argument copies; source dropdown isolation, merge settings checkbox and persistence, absence of manual group creation and explicit VPN activation buttons, combined server rule checkbox/save/reopen and no separate AUTO action, imported groups/rules, actual member tile invocation, search, collapse/navigation state, rule group-target dialog, subscription deletion, full strategy clear cancellation/confirmation and explicit bundled restore without local resurrection verified. Eight pages and group browser at 1160/640/480 in both themes captured. No VPN connection, WinINet/TCP setting change, TUN, driver start or route/DNS mutation was invoked.");
        }
        catch (Exception error) { File.WriteAllText(report, error.ToString()); }
        finally { _exiting = true;Close();Application.Current.Exit(); }
    }

    private async Task VerifyProvidedSubscriptionAsync(string directory)
    {
        var fixture = Environment.GetCommandLineArgs().FirstOrDefault(arg => arg.StartsWith("--subscription-fixture="))?[23..];
        var url = fixture is null ? Environment.GetEnvironmentVariable("SOL_QA_SUBSCRIPTION_URL") ?? throw new InvalidOperationException("QA subscription not supplied.")
            : await Infrastructure.SelectedTextFiles.ReadProtectedQaFixtureAsync(fixture);
        async Task Invoke(Microsoft.UI.Xaml.Controls.Button button)
        {
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button)
                .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();await Task.Delay(100);
        }
        async Task Add()
        {
            var pending = SubscriptionDialogAsync();await Task.Delay(100);
            var dialog = _activeDialog ?? throw new InvalidOperationException("Subscription dialog missing.");
            var input = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.TextBox>(dialog, box => box.Header?.ToString()?.StartsWith("HTTPS-ссылка") == true)!;
            input.Text = url;
            await Invoke(Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(dialog, b => b.Name == "PrimaryButton")!);
            await pending.WaitAsync(TimeSpan.FromSeconds(60));
        }
        void Verify()
        {
            var server = Model.Profiles.SingleOrDefault(p => p.Name.Equals("RU FAST", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("RU FAST missing after actual UI import.");
            var group = Model.ProxyGroups.Single(g => g.Name == "PROXY");
            if (Model.ServerProtocol(server.Id) != "WireGuard" || !group.Members.Contains(server.Id) || group.Kind != Sol.Core.Profiles.ProxyGroupKind.Select)
                throw new InvalidOperationException("WireGuard/group projection differs from source.");
            Model.Page = "servers";_serversTab = "Серверы";RefreshPage();_pageHost.UpdateLayout();
            if (Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(_pageHost, b => b.Tag?.ToString() == group.Id + ":" + server.Id) is null)
                throw new InvalidOperationException("RU FAST persisted but its member tile is missing.");
        }
        await Add();Verify();await CaptureAsync(Path.Combine(directory, "after-add.png"), _root);
        var subscription = Model.Subscriptions.Single();
        if (fixture is null) { Model.RefreshSubscriptionCommand.Execute(subscription);await Model.RefreshSubscriptionCommand.Execution; }
        else await Model.UpdateSubscriptionAsync(subscription, url, subscription.Name);
        Verify();await CaptureAsync(Path.Combine(directory, "after-refresh.png"), _root);
        Model.DeleteSubscriptionCommand.Execute(Model.Subscriptions.Single());await Model.DeleteSubscriptionCommand.Execution;
        if (Model.Subscriptions.Count != 0 || Model.Profiles.Count != 0) throw new InvalidOperationException("QA deletion incomplete.");
        await Add();Verify();await CaptureAsync(Path.Combine(directory, "after-readd.png"), _root);
    }
    private async Task CheckAsyncToggleAsync()
    {
        var enabled = false;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var command = Sol.Presentation.Command.FromAsync(async _ => { await release.Task;enabled = !enabled; }, error => throw error);
        var toggle = Toggle("QA asynchronous toggle", () => enabled, command);
        var previous = _pageHost.Content;_pageHost.Content = toggle;
        toggle.IsOn = true;
        if (toggle.IsEnabled) throw new InvalidOperationException("Async toggle was not disabled during its command.");
        release.SetResult();await command.Execution;
        if (!toggle.IsEnabled || !toggle.IsOn) throw new InvalidOperationException("Async toggle did not reactivate after its command without navigating.");
        _pageHost.Content = previous;
    }

    private async Task VerifySubscriptionScopeAsync(string directory, string sourceId)
    {
        Model.Page = "servers";_serversTab = "Серверы";RefreshPage();await Task.Delay(100);
        var selector = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ComboBox>(_pageHost, box => box.DisplayMemberPath == "Name")
            ?? throw new InvalidOperationException("Subscription source selector missing.");
        if (Model.MergeSubscriptions || selector.SelectedItem is not SubscriptionInfo selected || selected.Id != sourceId || Model.ScopedProfiles.Length != 2)
            throw new InvalidOperationException("Default source isolation is incorrect.");
        var other = Model.Subscriptions.First(s => s.Id != sourceId);
        selector.SelectedItem = other;await Task.Delay(100);
        if (Model.ScopedProfiles.Length != 1 || _visibleProxyGroups.ContainsKey(Model.ProxyGroups[0].Id))
            throw new InvalidOperationException("Switching source left foreign servers/groups visible.");
        selector.SelectedItem = Model.Subscriptions.Single(s => s.Id == sourceId);await Task.Delay(100);
        await CaptureAsync(Path.Combine(directory, "source-isolated.png"), _root);
        Model.Page = "settings";RefreshPage();await Task.Delay(100);
        var merge = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ToggleSwitch>(_pageHost, box => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box) == "Объединять подписки")
            ?? throw new InvalidOperationException("Merge subscriptions setting missing.");
        ((Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)new Microsoft.UI.Xaml.Automation.Peers.ToggleSwitchAutomationPeer(merge)
            .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Toggle)).Toggle();await Task.Delay(100);
        if (!Model.MergeSubscriptions || !_foundation.Model.Preferences.MergeSubscriptions || Model.ScopedProfiles.Length != 3)
            throw new InvalidOperationException("Merge setting was not applied/persisted.");
        Model.Page = "servers";RefreshPage();await Task.Delay(100);
        if (!_visibleProxyGroups.ContainsKey("$root") || !_visibleProxyGroups.ContainsKey(Model.ProxyGroups[0].Id))
            throw new InvalidOperationException("Merged list is missing source groups or standalone servers.");
        if (VisualElements<Microsoft.UI.Xaml.Controls.Button>(_pageHost).Any(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Создать группу"))
            throw new InvalidOperationException("Manual group creation is still exposed.");
        if (VisualElements<Microsoft.UI.Xaml.Controls.Button>(_pageHost).Any(button => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(button) == "Использовать группу для VPN"))
            throw new InvalidOperationException("Explicit VPN group activation button is still exposed.");
        await CaptureAsync(Path.Combine(directory, "sources-merged.png"), _root);
        Model.Page = "settings";RefreshPage();await Task.Delay(100);
        merge = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ToggleSwitch>(_pageHost, box => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box) == "Объединять подписки")!;
        ((Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)new Microsoft.UI.Xaml.Automation.Peers.ToggleSwitchAutomationPeer(merge)
            .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Toggle)).Toggle();await Task.Delay(100);
        if (Model.MergeSubscriptions || _foundation.Model.Preferences.MergeSubscriptions || Model.SelectedSubscriptionId != sourceId || Model.ScopedProfiles.Length != 2)
            throw new InvalidOperationException("Disabling merge did not restore the selected source.");
    }

    private async Task VerifyRuleSourceContextAsync(string directory)
    {
        const string config = "proxies:\n- {name: Shared server, type: socks5, server: 127.0.0.1, port: 10001}\nproxy-groups:\n- {name: PROXY, type: select, proxies: [Shared server]}\nrules:\n- DOMAIN-SUFFIX,source-context.example,PROXY";
        await Model.ImportAsync(config, "Source Alpha");var first = Model.SelectedSubscriptionId;
        var group = Model.ProxyGroups.Single(g => g.SubscriptionId == first);
        var rule = Model.Rules.Select(r => Model.GetEditableRule(r.Id)).Single(r => r?.SubscriptionId == first)!;
        await Model.ImportAsync(config.Replace("10001", "10002"), "Source Beta");
        Model.Page = "rules";RefreshPage();await Task.Delay(100);
        var pending = RuleDialogAsync(rule);await Task.Delay(150);
        var dialog = _activeDialog!;
        var target = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ComboBox>(dialog, box => box.Header?.ToString() == "Действие")!;
        var proxies = target.Items.Cast<Microsoft.UI.Xaml.Controls.ComboBoxItem>().Where(item => ((RuleActionChoice)item.Tag).Label == "PROXY").ToArray();
        if (proxies.Length != 1 || ((RuleActionChoice)proxies[0].Tag).Value != "group:" + group.Id || !ReferenceEquals(target.SelectedItem, proxies[0]))
            throw new InvalidOperationException("Editing an earlier source rule mixed the viewed subscription's PROXY into the selector.");
        await CaptureAsync(Path.Combine(directory, "own-source-rule-target.png"), dialog);dialog.Hide();await pending;
        Model.MergeSubscriptions = true;pending = RuleDialogAsync(rule);await Task.Delay(150);dialog = _activeDialog!;
        target = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ComboBox>(dialog, box => box.Header?.ToString() == "Действие")!;
        var choices = target.Items.Cast<Microsoft.UI.Xaml.Controls.ComboBoxItem>().Select(item => (RuleActionChoice)item.Tag).ToArray();
        if (choices.Select(c => c.Label).Distinct().Count() != choices.Length || !choices.Any(c => c.Label == "PROXY · Source Alpha") || !choices.Any(c => c.Label == "PROXY · Source Beta"))
            throw new InvalidOperationException("Merged same-name targets are indistinguishable.");
        target.IsDropDownOpen = true;await Task.Delay(100);
        var popup = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .Last(p => p.Child is FrameworkElement content && VisualElements<Microsoft.UI.Xaml.Controls.ComboBoxItem>(content).Count() > 1).Child as FrameworkElement;
        await CaptureAsync(Path.Combine(directory, "qualified-proxy-targets.png"), popup!);target.IsDropDownOpen = false;
        dialog.Hide();await pending;Model.MergeSubscriptions = false;
    }

    private async Task VerifyInlineRuleEditorAsync(string directory)
    {
        Model.Page = "rules";RefreshPage();await Task.Delay(100);
        var original = Model.Rules.Single(rule => rule.Name == "combined-qa.example");var revision = Model.RulesRevision;
        async Task Invoke(Microsoft.UI.Xaml.Controls.Button button)
        {
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button)
                .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();await Task.Delay(100);
        }
        async Task<Features.Rules.RuleEditorView> Open()
        {
            var row = VisualElements<Microsoft.UI.Xaml.Controls.ListViewItem>(_pageHost).Single(item => VisualElements<Microsoft.UI.Xaml.Controls.TextBlock>(item).Any(text => text.Text == original.Name));
            await Invoke(Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(row, button => button.Content?.ToString() == "Изменить")!);
            return Shared.UiElements.FindVisual<Features.Rules.RuleEditorView>(_pageHost, editor => editor.Name == "InlineRuleEditor")
                ?? throw new InvalidOperationException("Rule did not expand into an inline editor.");
        }
        var editor = await Open();
        var value = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.AutoSuggestBox>(editor, _ => true)!;value.Text = "discarded.example";
        await Invoke(Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(editor, button => button.Content?.ToString() == "Отмена")!);
        if (Model.RulesRevision != revision || Model.Rules.Single(r => r.Id == original.Id).Name != original.Name) throw new InvalidOperationException("Cancel wrote an inline draft.");
        editor = await Open();value = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.AutoSuggestBox>(editor, _ => true)!;
        value.Text = "";
        await Invoke(Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(editor, button => button.Content?.ToString() == "Сохранить")!);
        if (Model.RulesRevision != revision || !editor.IsLoaded || !VisualElements<Microsoft.UI.Xaml.Controls.TextBlock>(editor).Any(text => text.Style == Shared.UiElements.Style("InlineError") && text.Visibility == Visibility.Visible && text.Text.Length > 0))
            throw new InvalidOperationException("Inline invalid input was saved or lost its error/draft.");
        value.Text = "inline-qa.example";
        var kind = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ComboBox>(editor, box => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box) == "Тип условия")!;
        kind.SelectedItem = kind.Items.Cast<Microsoft.UI.Xaml.Controls.ComboBoxItem>().Single(item => ((RuleKindChoice)item.Tag).Kind == RuleValueKind.FullDomain);
        var action = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ComboBox>(editor, box => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box) == "Назначение правила")!;
        var group = Model.ProxyGroups.First();action.SelectedItem = action.Items.Cast<Microsoft.UI.Xaml.Controls.ComboBoxItem>().Single(item => ((RuleActionChoice)item.Tag).Value == "group:" + group.Id);
        await CaptureAsync(Path.Combine(directory, "inline-rule-editor.png"), _root);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(480, 840));await Task.Delay(150);
        await CaptureAsync(Path.Combine(directory, "inline-rule-editor-480.png"), _root);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1160, 840));await Task.Delay(100);
        await Invoke(Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(editor, button => button.Content?.ToString() == "Сохранить")!);
        var saved = Model.GetEditableRule(original.Id)!;
        if (saved.Domains.Single() != "full:inline-qa.example" || saved.Direction != "group:" + group.Id || !saved.UseZapret || Model.RulesRevision == revision)
            throw new InvalidOperationException("Inline edit did not preserve identity, condition, group target or zapret flag.");
        if (Shared.UiElements.FindVisual<Features.Rules.RuleEditorView>(_pageHost, form => form.Name == "InlineRuleEditor") is not null)
            throw new InvalidOperationException("Inline editor remained open after saving.");
    }

    private async Task VerifyCachedGeoAsync(string directory)
    {
        Model.Page = "domains";_domainsTab = "GEOSITE / GEOIP";RefreshPage();
        async Task WaitFor(string prefix)
        {
            for (var i = 0; i < 100; i++)
            {
                if (VisualElements<Microsoft.UI.Xaml.Controls.TextBlock>(_pageHost).Any(text => text.Text.StartsWith(prefix))) return;
                await Task.Delay(20);
            }
            throw new InvalidOperationException("Geo browser status missing: " + prefix);
        }
        await WaitFor("Сохранённая база отсутствует");
        var geoDirectory = Path.Combine(_foundation.DataDirectory, "geo");Directory.CreateDirectory(geoDirectory);
        var manifest = new Dictionary<string, string>();
        foreach (var (name, tag) in new[] { ("geosite.dat", "test"), ("geoip.dat", "ipqa") })
        {
            byte[] data = [10, 6, 10, 4, ..System.Text.Encoding.ASCII.GetBytes(tag)];
            File.WriteAllBytes(Path.Combine(geoDirectory, name), data);
            manifest[name] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
        }
        File.WriteAllText(Path.Combine(geoDirectory, "manifest.json"), System.Text.Json.JsonSerializer.Serialize(manifest));
        Model.Page = "home";RefreshPage();Model.Page = "domains";RefreshPage();
        await WaitFor("Открыта сохранённая база.");
        await WaitFor("test");
        if (!VisualElements<Microsoft.UI.Xaml.Controls.TextBlock>(_pageHost).Any(text => text.Text == "test")) throw new InvalidOperationException("Cached GEOSITE was not automatically displayed.");
        var type = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ComboBox>(_pageHost, box => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box) == "Тип географической базы")!;
        type.SelectedIndex = 1;await WaitFor("Открыта сохранённая база.");
        await WaitFor("ipqa");
        if (!VisualElements<Microsoft.UI.Xaml.Controls.TextBlock>(_pageHost).Any(text => text.Text == "ipqa")) throw new InvalidOperationException("Cached GEOIP was not automatically displayed.");
        Model.Page = "home";RefreshPage();Model.Page = "domains";RefreshPage();await WaitFor("Открыта сохранённая база.");
        type = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ComboBox>(_pageHost, box => Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(box) == "Тип географической базы")!;
        if (type.SelectedIndex != 1) throw new InvalidOperationException("Geo database selection was lost on navigation.");
        var refresh = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(_pageHost, button => button.Content?.ToString() == "Обновить базу")!;
        if (Math.Abs(type.ActualHeight - refresh.ActualHeight) > 1 || Math.Abs(type.TransformToVisual(_pageHost).TransformPoint(new(0, 0)).Y - refresh.TransformToVisual(_pageHost).TransformPoint(new(0, 0)).Y) > 1)
            throw new InvalidOperationException("Geo selector and refresh button are not aligned.");
        await CaptureAsync(Path.Combine(directory, "cached-geoip-auto-open.png"), _root);
        Model.Page = "zapret";_dpiTab = "Каталоги и настройки";RefreshPage();await Task.Delay(100);
        var processing = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.TextBlock>(_pageHost, text => text.Text == "Параметры обработки")!;
        var strategies = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.TextBlock>(_pageHost, text => text.Text == "Каталоги стратегий")!;
        if (processing.TransformToVisual(_pageHost).TransformPoint(new(0, 0)).Y >= strategies.TransformToVisual(_pageHost).TransformPoint(new(0, 0)).Y)
            throw new InvalidOperationException("DPI processing settings are below the strategy catalogs.");
        await CaptureAsync(Path.Combine(directory, "dpi-processing-first.png"), _root);_dpiTab = "Стратегии";
        _domainsTab = "Свои наборы";_geoIpSelected = false;
    }

    private async Task VerifyCombinedRuleDialogAsync(string directory)
    {
        Model.Page = "rules";RefreshPage();await Task.Delay(100);
        var pending = RuleDialogAsync();await Task.Delay(150);
        var dialog = _activeDialog ?? throw new InvalidOperationException("Rule dialog missing.");
        var target = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ComboBox>(dialog, box => box.Header?.ToString() == "Действие")!;
        if (target.Items.Cast<Microsoft.UI.Xaml.Controls.ComboBoxItem>().Any(item => ((RuleActionChoice)item.Tag).Label == "AUTO")) throw new InvalidOperationException("Separate AUTO action remains in the editor.");
        var server = Model.ScopedProfiles.First();
        var targets = target.Items.Cast<Microsoft.UI.Xaml.Controls.ComboBoxItem>().ToArray();
        var groupCount = Model.ScopedProxyGroups.Length;
        if (targets.Any(item => ((RuleActionChoice)item.Tag).Value == "vpn" || ((RuleActionChoice)item.Tag).Label.StartsWith("Группа:") || ((RuleActionChoice)item.Tag).Label.StartsWith("Сервер:")))
            throw new InvalidOperationException("Rule targets still show generic PROXY or type prefixes.");
        if (targets.Take(groupCount).Any(item => !((RuleActionChoice)item.Tag).Value.StartsWith("group:")) || ((RuleActionChoice)targets[groupCount].Tag).Value != "direct")
            throw new InvalidOperationException("Rule target groups are not before DIRECT and servers.");
        foreach (var item in targets)
        {
            var choice = (RuleActionChoice)item.Tag;
            if (item.FontWeight.Weight != Microsoft.UI.Text.FontWeights.Normal.Weight || item.Content is not Features.Rules.RuleTargetVisual visual || (visual.Glyph.Length > 0) != choice.Emphasized)
                throw new InvalidOperationException("Rule targets should use icons for groups/special actions and plain text for servers.");
        }
        target.IsDropDownOpen = true;await Task.Delay(150);
        var popup = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(_root.XamlRoot)
            .LastOrDefault(p => p.Child is FrameworkElement content && VisualElements<Microsoft.UI.Xaml.Controls.ComboBoxItem>(content).Count() > 1)?.Child as FrameworkElement
            ?? throw new InvalidOperationException("Rule target menu did not open.");
        if (!VisualElements<Microsoft.UI.Xaml.Controls.FontIcon>(popup).Any(icon => icon.Glyph == "\uE945" && icon.Visibility == Visibility.Visible))
            throw new InvalidOperationException("Special target icons are not rendered in the menu.");
        await CaptureAsync(Path.Combine(directory, "rule-target-icons-menu.png"), popup);target.IsDropDownOpen = false;
        target.SelectedItem = target.Items.Cast<Microsoft.UI.Xaml.Controls.ComboBoxItem>().Single(item => ((RuleActionChoice)item.Tag).Value == "group:" + server.Id);
        var combined = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.CheckBox>(dialog, box => box.Content?.ToString() == "Использовать также zapret")!;
        if (combined.Visibility != Visibility.Visible) throw new InvalidOperationException("Combined zapret option missing for a server target.");
        ((Microsoft.UI.Xaml.Automation.Provider.IToggleProvider)new Microsoft.UI.Xaml.Automation.Peers.CheckBoxAutomationPeer(combined)
            .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Toggle)).Toggle();
        Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.AutoSuggestBox>(dialog, box => box.Header?.ToString() == "Значение")!.Text = "combined-qa.example";
        await CaptureAsync(Path.Combine(directory, "combined-server-rule.png"), dialog);
        var save = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(dialog, button => button.Name == "PrimaryButton")!;
        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(save)
            .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();await pending;
        var row = Model.Rules.Single(rule => rule.Name == "combined-qa.example");
        var persisted = Model.GetEditableRule(row.Id)!;
        if (!persisted.UseZapret || persisted.Direction != "group:" + server.Id || !row.Direction.EndsWith(" / ZAPRET"))
            throw new InvalidOperationException("Combined server rule was not saved/projected.");
        var yaml = Model.ExportRulesYaml();
        if (yaml.Contains("GROUP:" + server.Id) || !yaml.Contains(server.Name + "+ZAPRET")) throw new InvalidOperationException("YAML still exposes the internal server ID.");
        Model.SaveRulesYaml(yaml, yaml, Model.RulesRevision);
        if (!Model.GetEditableRule(row.Id)!.UseZapret) throw new InvalidOperationException("Readable YAML lost the original rule identity or zapret flag.");
        Model.Page = "servers";_serversTab = "Серверы";RefreshPage();await Task.Delay(100);
        var tile = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Border>(_pageHost, surface => surface.Name == "ProxyMemberSurface" && surface.Tag?.ToString()?.EndsWith(":" + server.Id) == true)!;
        if (!Model.TargetUsesZapret(server.Id) || !VisualElements<Microsoft.UI.Xaml.Controls.FontIcon>(tile).Any(icon => icon.Glyph == "\uE945" && icon.Visibility == Visibility.Visible))
            throw new InvalidOperationException("Combined server card is missing its zapret indicator.");
        await CaptureAsync(Path.Combine(directory, "server-zapret-indicator.png"), _root);
        Model.Page = "rules";RefreshPage();await Task.Delay(100);
        pending = RuleDialogAsync(persisted);await Task.Delay(150);
        dialog = _activeDialog!;
        combined = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.CheckBox>(dialog, box => box.Content?.ToString() == "Использовать также zapret")!;
        if (combined.IsChecked != true) throw new InvalidOperationException("Editing lost the combined rule flag.");
        target = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.ComboBox>(dialog, box => box.Header?.ToString() == "Действие")!;
        target.SelectedItem = target.Items.Cast<Microsoft.UI.Xaml.Controls.ComboBoxItem>().Single(item => ((RuleActionChoice)item.Tag).Value == "block");
        if (combined.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Combined zapret is offered for blocking traffic.");
        dialog.Hide();await pending;
    }

    private async Task VerifyGroupBrowserAsync(string groupId)
    {
        Model.Page = "servers";_serversTab = "Серверы";RefreshPage();await Task.Delay(150);
        var group = Model.ProxyGroups.First(g => g.Id == groupId);
        var expander = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Expander>(_pageHost, e => e.Name == "Group_" + groupId)
            ?? throw new InvalidOperationException("Group browser is not on the default server tab.");
        expander.IsExpanded = true;await Task.Delay(50);
        var member = group.Members.First();
        var button = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(expander, b => b.Tag?.ToString() == groupId + ":" + member)
            ?? throw new InvalidOperationException("Direct member selection tile missing.");
        var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button);
        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
        for (var i = 0; i < 100 && (Model.IsBusy || Model.CurrentGroupMember(groupId) != member); i++) await Task.Delay(20);
        var surface = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Border>(expander, b => b.Tag?.ToString() == groupId + ":" + member);
        if (Model.CurrentGroupMember(groupId) != member || surface?.Style != Shared.UiElements.Style("ProxySelectedMemberSurface"))
            throw new InvalidOperationException("Member tile did not persist and highlight its selection.");
        expander.IsExpanded = false;Model.Page = "home";RefreshPage();Model.Page = "servers";RefreshPage();await Task.Delay(100);
        expander = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Expander>(_pageHost, e => e.Name == "Group_" + groupId)!;
        if (expander.IsExpanded) throw new InvalidOperationException("Collapsed group state was lost on navigation.");
        var search = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.TextBox>(_pageHost, box => box.PlaceholderText == "Поиск серверов и групп")!;
        search.Text = "no-match-group-browser-qa";await Task.Delay(50);
        if (Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.TextBlock>(_pageHost, text => text.Text.StartsWith("Ничего не найдено.") && text.Visibility == Visibility.Visible) is null)
            throw new InvalidOperationException("Group search empty feedback missing.");
        search.Text = "Group second";await Task.Delay(50);
        if (!expander.IsExpanded || Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(expander, b => b.Tag?.ToString() == groupId + ":" + group.Members.Last()) is null)
            throw new InvalidOperationException("Search did not reveal matching group members.");
        search.Text = "";await Task.Delay(50);
        if (_visibleProxyGroups.TryGetValue("$root", out var root)) root.IsExpanded = false;
    }

    private async Task VerifySubscriptionDeletionAsync(string groupId, string directory)
    {
        var group = Model.ProxyGroups.Single(g => g.Id == groupId);
        var source = Model.Subscriptions.Single(s => s.Id == group.SubscriptionId);
        await Model.SaveProxyGroupAsync(new("qa-delete-copy", "Копия для удаления", Sol.Core.Profiles.ProxyGroupKind.Select, group.Members));
        Model.Page = "servers";_serversTab = "Подписки";RefreshPage();await Task.Delay(100);
        var row = VisualElements<Microsoft.UI.Xaml.Controls.ListViewItem>(_pageHost).FirstOrDefault(item =>
            VisualElements<Microsoft.UI.Xaml.Controls.TextBlock>(item).Any(text => text.Text == source.Name))
            ?? throw new InvalidOperationException("Subscription row missing.");
        var delete = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(row, button => button.Content?.ToString() == "Удалить")!;
        void Invoke(Microsoft.UI.Xaml.Controls.Button button) => ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)
            new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button).GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
        Invoke(delete);await Task.Delay(100);
        var dialog = _activeDialog ?? throw new InvalidOperationException("Deletion confirmation missing.");
        await CaptureAsync(Path.Combine(directory, "subscription-delete-confirm.png"), dialog);
        Invoke(Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(dialog, button => button.Name == "PrimaryButton")!);
        for (var i = 0; i < 100 && (Model.IsBusy || Model.Subscriptions.Any(s => s.Id == source.Id)); i++) await Task.Delay(20);
        if (Model.Subscriptions.Any(s => s.Id == source.Id) || !Model.ProxyGroups.Single(g => g.Id == "qa-delete-copy").Members.SequenceEqual(new[] { "REJECT" }))
            throw new InvalidOperationException("Confirmed subscription deletion failed to preserve and repair its copied group.");
    }

    private async Task VerifyFullStrategyClearAsync(string directory)
    {
        var count = Model.Presets.Count;
        if (!Model.Presets.Any(p => p.Id.StartsWith("generated.sol."))) throw new InvalidOperationException("QA local strategy missing before clear.");
        Model.Page = "zapret";_dpiTab = "Стратегии";RefreshPage();await Task.Delay(100);
        async Task Invoke(Microsoft.UI.Xaml.Controls.Button button)
        {
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button)
                .GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();await Task.Delay(100);
        }
        Microsoft.UI.Xaml.Controls.Button ClearButton() => Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(_pageHost, b => b.Content?.ToString() == "Очистить все стратегии")!;
        await Invoke(ClearButton());
        await Invoke(Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(_activeDialog!, b => b.Name == "CloseButton")!);
        if (Model.Presets.Count != count) throw new InvalidOperationException("Cancelling strategy clear removed data.");
        await Invoke(ClearButton());
        await CaptureAsync(Path.Combine(directory, "strategy-clear-confirm.png"), _activeDialog);
        await Invoke(Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(_activeDialog!, b => b.Name == "PrimaryButton")!);
        for (var i = 0; i < 100 && (Model.IsBusy || Model.Presets.Count > 0); i++) await Task.Delay(20);
        if (Model.Presets.Count > 0 || Model.ZapretCommand.CanExecute(null) || Model.SelectedZapretPreset.Id != "none")
            throw new InvalidOperationException("Full strategy clear left entries or a runnable stale selection.");
        await CaptureAsync(Path.Combine(directory, "strategies-cleared.png"), _root);
        await Invoke(Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(_pageHost, b => b.Content?.ToString() == "Вернуть встроенные")!);
        await Model.RestoreZapretCatalogCommand.Execution;
        if (Model.Presets.Count == 0 || Model.Presets.Any(p => p.Id.StartsWith("generated.sol.")))
            throw new InvalidOperationException("Explicit restore revived deleted local strategies or missed bundled ones.");
        await CaptureAsync(Path.Combine(directory, "strategies-restored.png"), _root);
    }
}
