using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nearclip.App.Controls;

/// <summary>Three texts in one line: a device, an app and a time. When the line is too long the one in the middle is shortened first, then
/// the first one (DESIGN.md §9.6).</summary>
public sealed partial class CaptionPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        // The last one gets what it needs, the middle one what is left.
        foreach (var i in new[] { 2, 0, 1 })
        {
            var text = Children[i];
            text.Measure(new Size(Math.Max(0, availableSize.Width - width), availableSize.Height));
            width += text.DesiredSize.Width;
            height = Math.Max(height, text.DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (var text in Children)
        {
            text.Arrange(new Rect(x, 0, text.DesiredSize.Width, finalSize.Height));
            x += text.DesiredSize.Width;
        }
        return finalSize;
    }
}
