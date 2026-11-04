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
            // The old instance owns the engines and recovery journals until its orderly shutdown.
            await Sol.Infrastructure.Windows.ApplicationLauncher.WaitForPreviousInstanceAsync(Environment.GetCommandLineArgs());
            Main = new MainWindow(false);Main.Activate();
        }
        catch (Exception error) { WriteError(error);Exit(); }
    }
    internal static void WriteError(Exception error) => File.WriteAllText(Path.Combine(Path.GetTempPath(), "Sol.Visual-error.txt"), error.ToString());
}
