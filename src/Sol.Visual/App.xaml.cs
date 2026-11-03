using Microsoft.UI.Xaml;
namespace Sol.Visual;
public partial class App : Application
{
    public static MainWindow? Main { get; private set; }
    public App() { InitializeComponent();UnhandledException += (_, args) => WriteError(args.Exception); }
    protected override void OnLaunched(LaunchActivatedEventArgs args) { Main = new MainWindow(false);Main.Activate(); }
    internal static void WriteError(Exception error) => File.WriteAllText(Path.Combine(Path.GetTempPath(), "Sol.Visual-error.txt"), error.ToString());
}
