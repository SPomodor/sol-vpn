using System.Runtime.InteropServices;
using Sol.Infrastructure.Windows;

namespace Sol.Foundation.Tests;

public sealed class InterfaceStartupTests
{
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
