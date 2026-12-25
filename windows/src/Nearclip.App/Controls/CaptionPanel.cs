using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nearclip.App.Controls;

/// <summary>The line about an item: its device, app and time, a pin or its folder, and its keywords, or the app and the time on a large card. When that is too long
/// the app is shortened first (DESIGN.md §9.6). With keywords it goes altogether, then all of them but one do, and after that the ends of the folder's and the
/// device's name (§10.1). Where nothing of the device could be read any more, its icon is all there is of it.</summary>
public sealed partial class CaptionPanel : Panel
{
    /// <summary>Widths are rounded to whole pixels on their way.</summary>
    const double Rounding = 0.5;

    /// <summary>The parts that give way. Everything else gets the room it needs. The main one is the last: the device, or the time where that is not in the line.</summary>
    public UIElement? Main { get; set; }
    /// <summary>What stands between the main part and the rest, and goes with it.</summary>
    public UIElement? Dot { get; set; }
    public UIElement? App { get; set; }
    public UIElement? Folder { get; set; }
    public KeywordPanel? Keywords { get; set; }

    static double WidthOf(UIElement? part) => part?.DesiredSize.Width ?? 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var part in Children) part.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        if (Children.Sum(WidthOf) is var all && all > availableSize.Width + Rounding)
        {
            var left = availableSize.Width - (all - WidthOf(Main) - WidthOf(App) - WidthOf(Folder) - WidthOf(Keywords));
            var rest = left - WidthOf(Main) - WidthOf(Folder);
            Limit(App, WidthOf(Keywords) > 0 ? 0 : rest);
            Limit(Keywords, Math.Min(Math.Max(rest, Keywords?.Least ?? 0), left));
            left -= WidthOf(App) + WidthOf(Keywords);
            Limit(Folder, left - WidthOf(Main));
            Limit(Main, left - WidthOf(Folder));
            if (WidthOf(Main) == 0) Limit(Dot, 0);
        }
        return new Size(Children.Sum(WidthOf), Children.Max(part => part.DesiredSize.Height));

        void Limit(UIElement? part, double width)
        {
            if (part is null || WidthOf(part) <= width + Rounding) return;
            // A name goes altogether when no more than a letter or two would be left of it.
            if ((part == App || part == Folder || part == Main && Dot is not null) && width < part.DesiredSize.Height * 2.5) width = 0;
            part.Measure(new Size(Math.Max(0, width), availableSize.Height));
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
