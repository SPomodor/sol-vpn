using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Sol.Visual;

// Toolbars wrap at text-scaled and compact widths without dropping actions.
internal sealed class WrapPanel : Panel
{
    private const double Gap = 8;
    protected override Size MeasureOverride(Size availableSize)
    {
        double x = 0, y = 0, height = 0, width = 0;
        foreach (var child in Children)
        {
            child.Measure(availableSize);
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > availableSize.Width) { y += height + Gap;x = 0;height = 0; }
            width = Math.Max(width, x + size.Width);x += size.Width + Gap;height = Math.Max(height, size.Height);
        }
        return new(width, y + height);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0, y = 0, height = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > finalSize.Width) { y += height + Gap;x = 0;height = 0; }
            child.Arrange(new Rect(x, y, Math.Min(size.Width, finalSize.Width), size.Height));
            x += size.Width + Gap;height = Math.Max(height, size.Height);
        }
        return finalSize;
    }
}
