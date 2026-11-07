using System.Diagnostics;
using System.Security.Principal;

namespace Sol.Infrastructure.Windows;

public static class ApplicationLauncher
{
    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static async Task<bool> RestartElevatedAsync(IEnumerable<string> arguments)
    {
        using var current = Process.GetCurrentProcess();
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        info.ArgumentList.Add($"--wait-parent={current.Id}:{current.StartTime.ToUniversalTime().Ticks}");
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        try
        {
            using var child = await Task.Run(() => Process.Start(info)).ConfigureAwait(false);
            if (child is null) throw new InvalidOperationException("Не удалось перезапустить SOL с правами администратора.");
            return true;
        }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 1223) { return false; }
    }
    public static void RestartNormally(IEnumerable<string> arguments)
    {
        if (IsElevated()) throw new InvalidOperationException("Закройте SOL через «Выйти» и запустите обычным способом, без прав администратора.");
        using var current = Process.GetCurrentProcess();
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add($"--wait-parent={current.Id}:{current.StartTime.ToUniversalTime().Ticks}");
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var child = Process.Start(info) ?? throw new InvalidOperationException("Не удалось перезапустить SOL.");
    }

    public static async Task WaitForPreviousInstanceAsync(string[] arguments)
    {
        var parent = arguments.FirstOrDefault(arg => arg.StartsWith("--wait-parent="))?[14..]?.Split(':');
        if (parent is not { Length: 2 } || !int.TryParse(parent[0], out var pid) || !long.TryParse(parent[1], out var ticks)) return;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.StartTime.ToUniversalTime().Ticks == ticks)
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)).ConfigureAwait(false);
        }
        catch (ArgumentException) { /* Parent already exited. */ }
    }

    public static Task OpenTelegramAsync(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "tg") throw new ArgumentException("Нужна ссылка Telegram.");
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        return Task.CompletedTask;
    }
}
