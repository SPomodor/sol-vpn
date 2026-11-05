using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Sol.Visual;

// Equal-width native buttons: two columns on desktop, one on compact windows.
internal sealed class ProxyTilesPanel : Panel
{
    private const double Gap = 8, TileHeight = 52;
    private static int Columns(double width) => double.IsFinite(width) ? Math.Clamp((int)((width + Gap) / 300), 1, 3) : 2;
    protected override Size MeasureOverride(Size availableSize)
    {
        var columns = Columns(availableSize.Width);
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 600;
        var tileWidth = Math.Max(0, (width - Gap * (columns - 1)) / columns);
        foreach (var child in Children) child.Measure(new(tileWidth, TileHeight));
        var rows = (Children.Count + columns - 1) / columns;
        return new(width, rows == 0 ? 0 : rows * (TileHeight + Gap) - Gap);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        var columns = Columns(finalSize.Width);var tileWidth = Math.Max(0, (finalSize.Width - Gap * (columns - 1)) / columns);
        for (var i = 0; i < Children.Count; i++) Children[i].Arrange(new Rect(i % columns * (tileWidth + Gap), i / columns * (TileHeight + Gap), tileWidth, TileHeight));
        return finalSize;
    }
}
