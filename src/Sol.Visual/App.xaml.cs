using Microsoft.UI.Xaml;
namespace Sol.Visual;
public partial class App : Application
{
    public static MainWindow? Main { get; private set; }
    public App() { InitializeComponent();UnhandledException += (_, args) => WriteError(args.Exception); }
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "Sol.Visual-startup.log"),
                    $"{DateTimeOffset.Now:O} Запуск SOL, startup={Environment.GetCommandLineArgs().Contains("--startup")}, executable={Environment.ProcessPath}{Environment.NewLine}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            // The old instance owns the engines and recovery journals until its orderly shutdown.
            await Sol.Infrastructure.Windows.ApplicationLauncher.WaitForPreviousInstanceAsync(Environment.GetCommandLineArgs());
            Main = new MainWindow(false);Main.Activate();
        }
        catch (Exception error) { WriteError(error);Exit(); }
    }
    internal static void WriteError(Exception error)
    {
        try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "Sol.Visual-error.txt"), $"{DateTimeOffset.Now:O}{Environment.NewLine}{error}"); }
        catch (Exception writeError) when (writeError is IOException or UnauthorizedAccessException) { }
    }
}
