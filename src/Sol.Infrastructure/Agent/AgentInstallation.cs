using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Security.Principal;

namespace Sol.Infrastructure.Agent;

public sealed record AgentServiceState(bool Installed, bool Running, bool Automatic, string? Error = null);

public static class AgentInstallation
{
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SOL", "Agent");
    public static string Executable => Path.Combine(DirectoryPath, "Sol.Agent.exe");
    public static bool PackageNeedsUpdate(string directory)
    {
        if (!IsInstalled) return false;
        foreach (var name in new[] { "Sol.Infrastructure.dll", "Sol.Core.dll" })
        {
            var package = Path.Combine(directory, "agent", name);var installed = Path.Combine(DirectoryPath, name);
            if (!File.Exists(package) || !File.Exists(installed)) return true;
            using var source = File.OpenRead(package);using var target = File.OpenRead(installed);
            if (!System.Security.Cryptography.SHA256.HashData(source).SequenceEqual(System.Security.Cryptography.SHA256.HashData(target))) return true;
        }
        return false;
    }
    public static AgentServiceState ReadState() => ReadState(() =>
    {
        using var service = new ServiceController(AgentProtocol.ServiceName);
        return ReadState(() => service.Status, ReadAutomaticStart);
    });
    internal static AgentServiceState ReadState(Func<ServiceControllerStatus> status, Func<bool> automatic)
    {
        var running = status() == ServiceControllerStatus.Running;
        try { return new(true, running, automatic()); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            var failure = ReadState(() => throw error);
            return failure with { Installed = true, Running = running };
        }
    }
    internal static AgentServiceState ReadState(Func<AgentServiceState> query)
    {
        try { return query(); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            var native = error as Win32Exception ?? error.InnerException as Win32Exception;
            if (native?.NativeErrorCode == 1060) return new(false, false, false);
            return new(false, false, false, "Не удалось прочитать состояние службы SOL" + (native is null ? "" : $" (Windows {native.NativeErrorCode})") + ". " + error.Message);
        }
    }
    public static bool AutomaticStart => ReadState().Automatic;
    private static bool ReadAutomaticStart()
    {
        var manager = OpenSCManager(null, null, 1);
        if (manager == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var service = OpenService(manager, AgentProtocol.ServiceName, 1); // SERVICE_QUERY_CONFIG
            if (service == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                QueryServiceConfig(service, 0, 0, out var needed);
                var error = Marshal.GetLastWin32Error();
                if (error != 122) throw new Win32Exception(error);
                if (needed is < 12 or > 8192) throw new InvalidDataException("Некорректный размер конфигурации службы.");
                var buffer = Marshal.AllocHGlobal(needed);
                try
                {
                    if (!QueryServiceConfig(service, buffer, needed, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
                    return Marshal.ReadInt32(buffer, 4) == 2;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }
    public static bool Running => ReadState().Running;
    public static async Task<bool> ConfigureStartupAsync(bool automatic)
    {
        if (!await ManageAsync("config", AgentProtocol.ServiceName, "start=", automatic ? "auto" : "demand").ConfigureAwait(false)) return false;
        if (AutomaticStart != automatic) throw new InvalidOperationException("Windows не подтвердила изменение автозапуска агента.");
        return true;
    }
    public static Task<bool> StartAsync() => ManageAsync("start", AgentProtocol.ServiceName);
    public static async Task<bool> WaitUntilReadyAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var client = new AgentClient();
        while (!timeout.IsCancellationRequested)
        {
            try { await client.CallAsync<AgentStatus>(AgentOperation.Status, token: timeout.Token).ConfigureAwait(false);return true; }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested) { return false; }
            catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException or OperationCanceledException) { }
            try { await Task.Delay(500, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return false; }
        }
        return false;
    }
    private static async Task<bool> ManageAsync(params string[] arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe")) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Не удалось открыть управление службой.");
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException($"Диспетчер служб Windows не выполнил команду (код {process.ExitCode}).");
            return true;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { return false; }
    }
    public static bool IsInstalled => ReadState().Installed;
    public static string Status
    {
        get
        {
            var state = ReadState();
            if (state.Error != null) return state.Error;
            if (!state.Installed) return "Не установлена";
            return (state.Running ? "Работает" : "Остановлена") + (state.Automatic ? " · автоматически" : " · вручную") + " · SYSTEM";
        }
    }
    internal static void VerifyServer(uint pid)
    {
        var manager = OpenSCManager(null, null, 1);if (manager == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var service = OpenService(manager, AgentProtocol.ServiceName, 4); // QUERY_STATUS only; standard users must not need SERVICE_ALL_ACCESS.
            if (service == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!QueryServiceStatusEx(service, 0, out var status, Marshal.SizeOf<ServiceStatus>(), out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (pid != status.ProcessId || status.State != 4) throw new UnauthorizedAccessException("Ответ получен не от службы SOL в диспетчере Windows.");
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }
    public static async Task<bool> InstallAsync(string packageDirectory)
    {
        var source = Path.Combine(packageDirectory, "agent", "Sol.Agent.exe");
        if (!File.Exists(source)) throw new InvalidOperationException("Пакет службы отсутствует. Пересоберите SOL.");
        using var identity = WindowsIdentity.GetCurrent();
        var info = new ProcessStartInfo(source) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        info.ArgumentList.Add("--install");info.ArgumentList.Add(identity.User!.Value);
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить установку службы.");
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidOperationException("Установка службы SOL не завершена. Подробности в журнале установки в папке %TEMP%/SOL-Agent-install.log.");
            return true;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { return false; }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus { public uint Type, State, Controls, Win32Exit, ServiceExit, CheckPoint, WaitHint, ProcessId, Flags; }
    [DllImport("advapi32.dll", EntryPoint = "QueryServiceConfigW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryServiceConfig(nint service, nint config, int size, out int needed);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool QueryServiceStatusEx(nint service, int level, out ServiceStatus status, int size, out int needed);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint OpenService(nint manager, string name, uint access);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseServiceHandle(nint handle);
}
