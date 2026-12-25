using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nearclip.App.Controls;

/// <summary>The line about an item: its device, app and time, a pin or its folder, and its keywords. When that is too long the app is shortened first (DESIGN.md
/// §9.6). With keywords it goes altogether, then all of them but one do, and after that the ends of the folder's and the device's name (§10.1).</summary>
public sealed partial class CaptionPanel : Panel
{
    /// <summary>The parts that give way. Everything else gets the room it needs.</summary>
    public UIElement? Device { get; set; }
    public UIElement? App { get; set; }
    public UIElement? Folder { get; set; }
    public KeywordPanel? Keywords { get; set; }

    static double WidthOf(UIElement? part) => part?.DesiredSize.Width ?? 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var part in Children) part.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        if (Children.Sum(WidthOf) is var all && all > availableSize.Width)
        {
            var left = availableSize.Width - (all - WidthOf(Device) - WidthOf(App) - WidthOf(Folder) - WidthOf(Keywords));
            var rest = left - WidthOf(Device) - WidthOf(Folder);
            Limit(App, WidthOf(Keywords) > 0 ? 0 : rest);
            Limit(Keywords, Math.Min(Math.Max(rest, Keywords?.Least ?? 0), left));
            left -= WidthOf(App) + WidthOf(Keywords);
            Limit(Folder, left - WidthOf(Device));
            Limit(Device, left - WidthOf(Folder));
        }
        return new Size(Children.Sum(WidthOf), Children.Max(part => part.DesiredSize.Height));

        void Limit(UIElement? part, double width)
        {
            if (WidthOf(part) > width) part!.Measure(new Size(Math.Max(0, width), availableSize.Height));
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (var part in Children)
        {
            part.Arrange(new Rect(x, 0, WidthOf(part), finalSize.Height));
            x += WidthOf(part);
        }
        return finalSize;
    }
}
