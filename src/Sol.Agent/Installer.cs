using System.Diagnostics;
using System.ComponentModel;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using Sol.Infrastructure.Agent;

namespace Sol.Agent;

internal static class Installer
{
    public static void ConfigureStartup(string mode)
    {
        RequireAdmin();if (mode is not ("auto" or "manual")) throw new ArgumentException("Неизвестный режим запуска.");
        Sc("config", AgentProtocol.ServiceName, "start=", mode == "auto" ? "auto" : "demand");
    }
    public static void Start() { RequireAdmin();Sc("start", AgentProtocol.ServiceName); }
    public static void Install(SecurityIdentifier owner)
    {
        RequireAdmin();
        if (!owner.IsAccountSid()) throw new ArgumentException("Нужна учётная запись владельца SOL.");
        var source = Path.GetFullPath(AppContext.BaseDirectory);
        var target = Path.GetFullPath(AgentInstallation.DirectoryPath);
        if (source.TrimEnd('\\').Equals(target, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Устанавливайте службу из пакета новой сборки SOL.");
        if (ServiceExists())
        {
            var previousOwner = File.ReadAllText(Path.Combine(target, "owner.sid")).Trim();
            if (previousOwner != owner.Value) throw new InvalidOperationException("Служба уже принадлежит другой учётной записи. Сначала удалите прежнюю установку.");
            Stop();
        }
        SecureDirectory(Path.GetDirectoryName(target)!);
        SecureDirectory(target);
        var dataRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SOL");
        if (!ServiceExists()) { SecureDirectory(dataRoot);SecureDirectory(Path.Combine(dataRoot, "Agent")); }
        Copy(source, target);
        File.WriteAllText(Path.Combine(target, "owner.sid"), owner.Value);
        SecureDirectory(target);
        var binary = "\"" + AgentInstallation.Executable + "\"";
        var startup = "auto";
        if (ServiceExists())
        {
            var state = AgentInstallation.ReadState();
            if (state.Error is null) startup = state.Automatic ? "auto" : "demand";
            else Console.Error.WriteLine(state.Error + " Повторная установка восстановит автоматический запуск службы.");
        }
        var exists = ServiceExists();
        try
        {
            Sc(exists ? "config" : "create", AgentProtocol.ServiceName, "binPath=", binary, "start=", startup, "obj=", "LocalSystem", "DisplayName=", "SOL Agent");
        }
        catch (Win32Exception error) when (exists && error.NativeErrorCode == 2)
        {
            // SCM can retain a stopped service whose registry configuration was removed.
            // The owner check and Stop above must succeed before repairing this registration.
            Sc("delete", AgentProtocol.ServiceName);
            var deadline = Stopwatch.StartNew();
            while (ServiceExists())
            {
                if (deadline.Elapsed > TimeSpan.FromSeconds(15))
                    throw new InvalidOperationException("Windows ожидает удаления повреждённой службы SOL. Закройте оснастку служб и повторите установку.", error);
                Thread.Sleep(100);
            }
            Sc("create", AgentProtocol.ServiceName, "binPath=", binary, "start=", startup, "obj=", "LocalSystem", "DisplayName=", "SOL Agent");
        }
        Sc("description", AgentProtocol.ServiceName, "Сетевые движки SOL: mihomo и zapret2. Управление доступно только владельцу установки.");
        Sc("failure", AgentProtocol.ServiceName, "reset=", "86400", "actions=", "restart/5000/restart/15000/restart/60000");
        Sc("failureflag", AgentProtocol.ServiceName, "1");
        Sc("start", AgentProtocol.ServiceName);
        using var service = new ServiceController(AgentProtocol.ServiceName);service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
    }
    public static void Uninstall()
    {
        RequireAdmin();if (!ServiceExists()) return;Stop();Sc("delete", AgentProtocol.ServiceName);
        // Keep protected state and binaries for recovery and inspection. Never recursively delete a computed installation path.
    }
    private static void RequireAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) throw new UnauthorizedAccessException("Установка службы требует подтверждения UAC.");
    }
    private static bool ServiceExists() => ServiceController.GetServices().Any(service => { using (service) return service.ServiceName == AgentProtocol.ServiceName; });
    private static void Stop()
    {
        using var service = new ServiceController(AgentProtocol.ServiceName);
        if (service.Status == ServiceControllerStatus.Stopped) return;
        service.Stop();service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(40));
    }
    private static void Sc(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30000)) { process.Kill(true);throw new System.TimeoutException("Диспетчер служб не ответил."); }
        if (process.ExitCode != 0) throw new Win32Exception(process.ExitCode, "SCM: " + output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult());
    }
    private static void SecureDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Каталог службы не может быть ссылкой.");
        var acl = new DirectorySecurity();acl.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        new DirectoryInfo(path).SetAccessControl(acl);
    }
    private static void Copy(string source, string destination)
    {
        foreach (var entry in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Пакет службы содержит ссылку.");
            var target = Path.Combine(destination, entry.Name);
            if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0) throw new IOException("Файл службы является ссылкой.");
            if (entry is DirectoryInfo directory) { SecureDirectory(target);Copy(directory.FullName, target); }
            else if (entry.Name != "owner.sid")
            {
                File.Copy(entry.FullName, target, true);
                var acl = new FileSecurity();acl.SetAccessRuleProtection(true, false);
                foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
                    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, AccessControlType.Allow));
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, AccessControlType.Allow));
                acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));new FileInfo(target).SetAccessControl(acl);
            }
        }
    }
}
