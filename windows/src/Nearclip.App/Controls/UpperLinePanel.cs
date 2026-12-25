using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nearclip.App.Controls;

/// <summary>The middle of the line above the row of cards (DESIGN.md §10.4). It has four parts, in this order: the filters and folders, the button for a new snippet
/// behind them, which keys do what, and what is going on, at the end. That gets the room it needs, and the folders get theirs before the keys, which only show in what
/// is left. When there are more folders than there is room for they scroll, and the button is only as long as its sign.</summary>
public sealed partial class UpperLinePanel : Panel
{
    /// <summary>What the button says behind its sign.</summary>
    public UIElement? ButtonWords { get; set; }

    ScrollViewer Folders => (ScrollViewer)Children[0];
    UIElement Button => Children[1];
    UIElement Keys => Children[2];
    UIElement News => Children[3];

    protected override Size MeasureOverride(Size availableSize)
    {
        Measure(News, double.PositiveInfinity);
        Measure(Button, double.PositiveInfinity);
        var room = availableSize.Width - News.DesiredSize.Width;
        Measure(Folders, room - Button.DesiredSize.Width);
        // As wide as all of them, however much of that shows.
        if (Folders.Content is UIElement all && all.DesiredSize.Width > room - Button.DesiredSize.Width && ButtonWords is { } words)
        {
            Measure(Button, Button.DesiredSize.Width - words.DesiredSize.Width);
            Measure(Folders, room - Button.DesiredSize.Width);
        }
        Measure(Keys, room - Folders.DesiredSize.Width - Button.DesiredSize.Width);
        return new Size(Math.Min(Children.Sum(part => part.DesiredSize.Width), availableSize.Width), Children.Max(part => part.DesiredSize.Height));

        void Measure(UIElement part, double width) => part.Measure(new Size(Math.Max(0, width), availableSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double left = 0, right = finalSize.Width;
        foreach (var part in new[] { Folders, Button })
        {
            part.Arrange(new Rect(left, 0, part.DesiredSize.Width, finalSize.Height));
            left += part.DesiredSize.Width;
        }
        foreach (var part in new[] { News, Keys })
        {
            right -= part.DesiredSize.Width;
            part.Arrange(new Rect(right, 0, part.DesiredSize.Width, finalSize.Height));
        }
        return finalSize;
    }
}
