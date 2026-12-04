using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Sol.Infrastructure.Windows;

public sealed class InterfaceStartup(string? startupDirectory = null, string? approvalKeyPath = null)
{
    private string Link => Path.Combine(startupDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.Startup), "SOL.lnk");
    private string ApprovalKey => approvalKeyPath ?? @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
    public bool Registered => File.Exists(Link);
    public bool Enabled
    {
        get
        {
            if (!Registered) return false;
            if (startupDirectory is not null && approvalKeyPath is null) return true;
            using var key = Registry.CurrentUser.OpenSubKey(ApprovalKey);
            // Explorer stores 2 = enabled, 3 = disabled; newer states preserve this low bit.
            return key?.GetValue("SOL.lnk") is not byte[] { Length: > 0 } value || (value[0] & 1) == 0;
        }
    }
    private void AllowStartup()
    {
        if (startupDirectory is not null && approvalKeyPath is null) return;
        using var key = Registry.CurrentUser.CreateSubKey(ApprovalKey);
        key.SetValue("SOL.lnk", new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
    }
    public void Configure(bool enabled, string executable, bool inTray)
    {
        if (!enabled) { if (File.Exists(Link)) File.Delete(Link);return; }
        executable = Path.GetFullPath(executable);
        if (!File.Exists(executable) || !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Исполняемый файл SOL не найден.");
        Directory.CreateDirectory(Path.GetDirectoryName(Link)!);
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Shell недоступна.");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic? shortcut = null;
        try
        {
            shortcut = shell.CreateShortcut(Link);
            shortcut.TargetPath = executable;shortcut.WorkingDirectory = Path.GetDirectoryName(executable);
            shortcut.Arguments = inTray ? "--startup --start-in-tray" : "--startup";
            shortcut.Description = "SOL";shortcut.Save();AllowStartup();
        }
        finally { if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);Marshal.FinalReleaseComObject(shell); }
    }
}
