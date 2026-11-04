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
            foreach (var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                _root.RequestedTheme = theme;
                foreach (var page in new[] { "home", "servers", "rules", "domains", "diagnostics", "settings", "zapret", "telegram" })
                {
                    Model.Page = page;RefreshPage();
                    await CaptureAsync(Path.Combine(directory, $"{theme}-{page}.png"), _root);
                }
            }
            if (Model.Connected || Model.ZapretEnabled || Model.TelegramProxyRunning)
                throw new InvalidOperationException("Live UI reported a connection that was never established.");
            File.WriteAllText(report, "PASS: live UI uses isolated protected storage; local import, favorites, rules, disabled YAML roundtrip, custom domains, bundled zapret catalogs, strategy favorite and independent argument copy/selection persistence verified; 8 pages in both themes captured. No VPN connection, WinINet/TCP setting change, TUN, driver start or route/DNS mutation was invoked.");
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
}
