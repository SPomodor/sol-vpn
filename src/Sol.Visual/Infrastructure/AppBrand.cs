using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Sol.Visual;

internal static class AppBrand
{
    public static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "sol.ico");
    public static void Apply(Window window) => window.AppWindow.SetIcon(IconPath);
    public static Image Mark(double size) => new()
    {
        Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "sol.png"))),
        Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center
    };
}
