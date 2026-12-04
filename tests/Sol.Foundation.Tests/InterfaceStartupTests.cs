using System.Runtime.InteropServices;
using Sol.Infrastructure.Windows;

namespace Sol.Foundation.Tests;

public sealed class InterfaceStartupTests
{
    [Fact]
    public void WindowsDisabledStartupIsNotReportedAsEnabledAndExplicitEnableClearsBlock()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SOL-startup-disabled-" + Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        var keyPath = "Software\\SOL.Tests\\" + Guid.NewGuid().ToString("N");
        try
        {
            var executable = Path.Combine(directory, "SOL.exe");File.WriteAllBytes(executable, []);
            var startup = new InterfaceStartup(directory, keyPath);startup.Configure(true, executable, true);
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(keyPath)) key.SetValue("SOL.lnk", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
            Assert.False(startup.Enabled);Assert.True(startup.Registered);
            startup.Configure(true, executable, true);Assert.True(startup.Enabled);
            startup.Configure(false, executable, false);Assert.False(startup.Registered);
        }
        finally { Directory.Delete(directory, true);Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(keyPath, false); }
    }
    [Fact]
    public void StartupShortcutQuotesExecutableAndUpdatesTrayArgumentWithoutTouchingUserStartup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SOL startup test " + Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        try
        {
            var executable = Path.Combine(directory, "SOL app.exe");File.WriteAllBytes(executable, []);
            var startup = new InterfaceStartup(directory);Assert.False(startup.Enabled);
            startup.Configure(true, executable, true);Assert.True(startup.Enabled);
            var type = Type.GetTypeFromProgID("WScript.Shell")!;dynamic shell = Activator.CreateInstance(type)!;
            try
            {
                void Verify(string expected)
                {
                    dynamic link = shell.CreateShortcut(Path.Combine(directory, "SOL.lnk"));
                    try { Assert.Equal(executable, (string)link.TargetPath);Assert.Equal(expected, (string)link.Arguments); }
                    finally { Marshal.FinalReleaseComObject(link); }
                }
                Verify("--startup --start-in-tray");startup.Configure(true, executable, false);Verify("--startup");
            }
            finally { Marshal.FinalReleaseComObject(shell); }
            startup.Configure(false, executable, false);Assert.False(startup.Enabled);
        }
        finally { Directory.Delete(directory, true); }
    }
}
