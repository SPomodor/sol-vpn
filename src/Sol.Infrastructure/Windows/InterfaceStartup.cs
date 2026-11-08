using System.Runtime.InteropServices;

namespace Sol.Infrastructure.Windows;

public sealed class InterfaceStartup(string? startupDirectory = null)
{
    private string Link => Path.Combine(startupDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.Startup), "SOL.lnk");
    public bool Enabled => File.Exists(Link);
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
            shortcut.Description = "SOL";shortcut.Save();
        }
        finally { if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);Marshal.FinalReleaseComObject(shell); }
    }
}
