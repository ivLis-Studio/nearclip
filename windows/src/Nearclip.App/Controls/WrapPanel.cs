using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nearclip.App.Controls;

/// <summary>Things next to each other, in as many lines as they need.</summary>
public sealed partial class WrapPanel : Panel
{
    public double Spacing { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(availableSize);
        return Lay(availableSize.Width, null);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Lay(finalSize.Width, (child, place) => child.Arrange(place));
        return finalSize;
    }

    Size Lay(double width, Action<UIElement, Rect>? arrange)
    {
        double x = 0, y = 0, right = 0, height = 0;
        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            // Widths are rounded to whole pixels on their way.
            if (x > 0 && x + size.Width > width + 0.5) (x, y, height) = (0, y + height + Spacing, 0);
            arrange?.Invoke(child, new Rect(x, y, size.Width, size.Height));
            (right, height) = (Math.Max(right, x + size.Width), Math.Max(height, size.Height));
            x += size.Width + Spacing;
        }
        return new Size(right, y + height);
    }
}
