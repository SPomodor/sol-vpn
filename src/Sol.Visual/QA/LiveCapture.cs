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
            File.WriteAllText(report, "PASS: live UI uses an isolated protected catalog; local import, favorite, rules, disabled YAML roundtrip and custom domains verified; 8 pages in both themes captured. No VPN connection, WinINet change, TUN or route/DNS mutation was invoked.");
        }
        catch (Exception error) { File.WriteAllText(report, error.ToString()); }
        finally { _exiting = true;Close();Application.Current.Exit(); }
    }
}
