using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nearclip.App.Controls;

/// <summary>The folder and the keywords at the bottom of a card (DESIGN.md §10.4). When there is no room for both of them the folder goes, rather than the
/// keyword that was looked for.</summary>
public sealed partial class MarkPanel : Panel
{
    const double Gap = 5;
    bool _hidesFolder;

    public UIElement? Folder { get; set; }
    /// <summary>What the keywords stand on, and the keywords.</summary>
    public UIElement? KeywordPill { get; set; }
    public KeywordPanel? Keywords { get; set; }

    IEnumerable<UIElement> Shown => Children.Where(child => child.Visibility == Visibility.Visible && !(_hidesFolder && child == Folder));

    double All => Shown.Sum(child => child.DesiredSize.Width + Gap) - Gap;

    protected override Size MeasureOverride(Size availableSize)
    {
        _hidesFolder = false;
        foreach (var child in Children) child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        if (!Shown.Any()) return default;
        if (All > availableSize.Width && (KeywordPill is { Visibility: Visibility.Visible } ? KeywordPill : Folder) is { } gives)
        {
            double Rest() => availableSize.Width - (All - gives.DesiredSize.Width);
            // The pill is as much wider than its keywords as its padding.
            if (gives == KeywordPill && Keywords is { } keywords) _hidesFolder = Rest() < keywords.Least + gives.DesiredSize.Width - keywords.DesiredSize.Width;
            gives.Measure(new Size(Math.Max(0, Rest()), availableSize.Height));
        }
        return new Size(Math.Min(All, availableSize.Width), Shown.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (var child in Children)
        {
            var shows = Shown.Contains(child);
            child.Arrange(shows ? new Rect(x, 0, child.DesiredSize.Width, finalSize.Height) : default);
            if (shows) x += child.DesiredSize.Width + Gap;
        }
        return finalSize;
    }
}
