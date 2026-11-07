using Sol.Infrastructure.Windows;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private bool _elevating;

    private async Task<bool> RequestElevationAsync(string action)
    {
        if (_foundation.Live?.UsesAgent == true || ApplicationLauncher.IsElevated()) return false;
        if (_elevating) return true;
        _elevating = true;
        try
        {
            var arguments = new List<string> { "--elevated-action=" + action, "--page=" + Model.Page };
            if (Model.Connected) arguments.Add("--resume-vpn");
            if (Model.ZapretEnabled) arguments.Add("--resume-zapret");
            if (Model.TelegramProxyRunning) arguments.Add("--resume-telegram");
            // UAC may remain open for a while. Keep the UI and current engines responsive until approval.
            if (await ApplicationLauncher.RestartElevatedAsync(arguments)) await ExitAsync();
            else Model.Notice("Запрос прав отменён. SOL продолжает работать с текущими настройками.");
        }
        finally { _elevating = false; }
        return true;
    }

    private async Task ResumeElevatedActionAsync(string[] args)
    {
        var action = args.FirstOrDefault(arg => arg.StartsWith("--elevated-action="))?[18..];
        if (action is null || !ApplicationLauncher.IsElevated()) return;
        async Task Execute(Sol.Presentation.Command command, object? value = null)
        {
            if (!command.CanExecute(value)) return;
            command.Execute(value);await command.Execution;
        }
        if (action == "tun") await Execute(Model.CaptureCommand, "tun");
        if (args.Contains("--resume-telegram")) await Execute(Model.ToggleTelegramCommand);
        if (args.Contains("--resume-zapret") || action == "zapret") await Execute(Model.ZapretCommand);
        if (args.Contains("--resume-vpn") || action is "vpn" or "tun") await ConnectAsync();
        if (action == "auto-check") await Execute(Model.AutoCheckCommand);
    }
}
