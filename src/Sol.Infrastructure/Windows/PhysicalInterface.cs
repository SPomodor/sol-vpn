using System.Diagnostics;
using System.Text.Json;

namespace Sol.Infrastructure.Windows;

internal static class PhysicalInterface
{
    public static async Task<int> GetIndexAsync(CancellationToken token)
    {
        // Read-only route lookup. The SOL TUN default route must never become winws2's capture interface.
        const string script = "$ErrorActionPreference='Stop'; $route=Get-NetRoute -PolicyStore ActiveStore -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' | Where-Object InterfaceAlias -ne 'SOL-TUN' | Where-Object {(Get-NetAdapter -InterfaceIndex $_.InterfaceIndex -ErrorAction SilentlyContinue).Status -eq 'Up'} | Sort-Object @{Expression={$_.RouteMetric+(Get-NetIPInterface -InterfaceIndex $_.InterfaceIndex -AddressFamily IPv4).InterfaceMetric}} | Select-Object -First 1; if(-not $route){throw 'No active default route'}; $route.InterfaceIndex | ConvertTo-Json -Compress";
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", script }) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Не удалось прочитать сетевой интерфейс.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var output = process.StandardOutput.ReadToEndAsync(deadline.Token);
        var errors = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            var text = await output.ConfigureAwait(false);await errors.ConfigureAwait(false);
            if (process.ExitCode != 0 || text.Length > 32 || !int.TryParse(text.Trim(), out var index) || index <= 0)
                throw new InvalidOperationException("Не удалось определить физический интерфейс zapret2.");
            return index;
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
