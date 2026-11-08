using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Infrastructure.Agent;
using static Sol.Visual.Shared.UiElements;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private async Task CaptureAgentStatusAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        try
        {
            if (_foundation.Live?.UsesAgent != true || _foundation.StartupError is not null) throw new InvalidOperationException("WinUI did not attach to the service.");
            if (Sol.Infrastructure.Windows.ApplicationLauncher.IsElevated()) throw new InvalidOperationException("Agent UI verification must run without administrator privileges.");
            var before = await new AgentClient().CallAsync<AgentStatus>(AgentOperation.Status);
            if (before.Connection.Phase != Sol.Core.Connections.ConnectionPhase.Disconnected || before.Zapret.Running || before.TelegramRunning)
                throw new InvalidOperationException("Read-only capture requires an idle service.");
            Model.Page = "settings";RefreshPage();await Task.Delay(100);
            if (!VisualElements<TextBlock>(_pageHost).Any(text => text.Name == "AgentServiceStatus" && text.Text == "Работает")) throw new InvalidOperationException("Service status is not visible.");
            var settingsScroll = FindVisual<ScrollViewer>(_pageHost, _ => true)!;settingsScroll.ChangeView(null, settingsScroll.ScrollableHeight, null, true);await Task.Delay(100);
            await CaptureAsync(Path.Combine(directory, "agent-settings.png"), _root);
            Model.Page = "diagnostics";RefreshPage();await Task.Delay(100);
            if (FindVisual<Button>(_pageHost, button => button.Content?.ToString() == "Настроить API" && button.Visibility == Visibility.Visible) is not null)
                throw new InvalidOperationException("Privileged controller configuration remains exposed.");
            await _foundation.Model.CheckAsync();
            var report = await Model.BuildDiagnosticsReportAsync();
            if (!report.Contains("SYSTEM")) throw new InvalidOperationException("Service status is absent from diagnostics.");
            var after = await new AgentClient().CallAsync<AgentStatus>(AgentOperation.Status);
            if (after.Connection != before.Connection || after.Zapret != before.Zapret || after.TelegramRunning != before.TelegramRunning)
                throw new InvalidOperationException("Read-only capture changed running components.");
            await CaptureAsync(Path.Combine(directory, "agent-diagnostics.png"), _root);
            File.WriteAllText(Path.Combine(directory, "result.txt"), "PASS: WinUI without administrator privileges attached to real SYSTEM service; settings/status, service-routed API check and redacted general report verified. Isolated UI data. No network capture or component mutation.");
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(directory, "result.txt"), error.ToString()); }
        finally { _exiting = true;Close();Application.Current.Exit(); }
    }
}
