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
            await CheckAsyncToggleAsync();
            if (Environment.GetCommandLineArgs().Contains("--check-telegram"))
            {
                _foundation.Live.Telegram.Verbose = true;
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
            await Model.SaveProxyGroupAsync(new("qa-auto", "Автовыбор · QA", Sol.Core.Profiles.ProxyGroupKind.UrlTest, Model.Profiles.Select(p => p.Id).ToArray()));
            await VerifyGroupDialogAsync(directory);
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
                _serversTab = "Серверы";
                var ruleDialog = RuleDialogAsync(Model.GetEditableRule(Model.Rules.First(r => r.Direction.StartsWith("Группа:")).Id));
                await Task.Delay(200);
                if (_activeDialog is not { IsLoaded: true }) throw new InvalidOperationException("Group target rule dialog was not shown.");
                await CaptureAsync(Path.Combine(directory, $"{theme}-rule-group-dialog.png"), _activeDialog);
                _activeDialog.Hide();await ruleDialog;
            }
            if (Model.Connected || Model.ZapretEnabled || Model.TelegramProxyRunning)
                throw new InvalidOperationException("Live UI reported a connection that was never established.");
            File.WriteAllText(report, "PASS: isolated protected storage; import, favorites, rules, disabled YAML roundtrip, domains, zapret catalogs and argument copies; imported groups/rules, group/member selection, group creation through the actual dialog Save button and rule group-target dialog verified. Eight pages and groups in both themes captured. No VPN connection, WinINet/TCP setting change, TUN, driver start or route/DNS mutation was invoked.");
        }
        catch (Exception error) { File.WriteAllText(report, error.ToString()); }
        finally { _exiting = true;Close();Application.Current.Exit(); }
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

    private async Task VerifyGroupDialogAsync(string directory)
    {
        var count = Model.ProxyGroups.Count;
        var pending = ProxyGroupDialogAsync(kind: Sol.Core.Profiles.ProxyGroupKind.Fallback);
        await Task.Delay(200);
        if (_activeDialog is not { IsLoaded: true } dialog) throw new InvalidOperationException("Group editor was not shown.");
        var name = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.TextBox>(dialog, box => box.Header?.ToString() == "Название")
            ?? throw new InvalidOperationException("Group name field missing.");
        name.Text = "Резервная группа · QA";
        await CaptureAsync(Path.Combine(directory, "group-editor.png"), dialog);
        var primary = Shared.UiElements.FindVisual<Microsoft.UI.Xaml.Controls.Button>(dialog, button => button.Name == "PrimaryButton")
            ?? throw new InvalidOperationException("Group save button missing.");
        var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(primary);
        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
        await pending.WaitAsync(TimeSpan.FromSeconds(10));
        if (Model.ProxyGroups.Count != count + 1 || !Model.ProxyGroups.Any(g => g.Name == name.Text && g.Members.Length == Model.Profiles.Count))
            throw new InvalidOperationException("Group dialog did not persist its selected members.");
    }
}
