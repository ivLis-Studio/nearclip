using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.Core;
using Windows.Foundation;

namespace Nearclip.App.Controls;

/// <summary>The keywords of an item in one line (DESIGN.md §10.1): as many as there is room for, at least one, and how many more there are.</summary>
public sealed partial class KeywordPanel : Panel
{
    const double Gap = 5;
    int _count, _shown;

    /// <summary>However much room there is.</summary>
    public int Most { get; set; } = int.MaxValue;

    /// <summary>The room that one of them needs, with the margin.</summary>
    public double Least { get; private set; }

    /// <param name="search">What it finds comes first and is filled, so that it is clear why the item is there. Null: nothing is looked for.</param>
    /// <returns>The texts in the accent color.</returns>
    public IEnumerable<TextBlock> Show(IReadOnlyList<string> keywords, SearchQuery? search)
    {
        _count = keywords.Count;
        Children.Clear();
        foreach (var keyword in keywords.OrderBy(k => search?.Finds(k) == true ? 0 : 1)) Children.Add(Label(keyword, search?.Finds(keyword) == true, 11.5));
        // One for every number of them that can be left out.
        for (var more = 1; more < _count; more++) Children.Add(Text("+" + more, "TextIris", 11.5));
        Visibility = _count > 0 ? Visibility.Visible : Visibility.Collapsed;
        return Children.OfType<TextBlock>();
    }

    /// <summary>"#account"</summary>
    public static FrameworkElement Label(string keyword, bool isFound, double size) => !isFound ? Text("#" + keyword, "TextIris", size) : new Border
    {
        Child = Text("#" + keyword, "TextOnIris", size), Padding = new Thickness(5, 0, 5, 1), CornerRadius = new CornerRadius(7), Style = Themed.Style("FillIris"),
    };

    static TextBlock Text(string text, string style, double size) =>
        new() { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, Style = Themed.Style(style) };

    /// <summary>"+2"; null: all of them show.</summary>
    UIElement? More => _shown < _count ? Children[_count + (_count - _shown) - 1] : null;

    /// <summary>Shows this many, and says how much room they need.</summary>
    double Take(int shown)
    {
        _shown = shown;
        return Children.Take(shown).Sum(k => k.DesiredSize.Width) + (shown - 1) * Gap + (More is { } more ? Gap + more.DesiredSize.Width : 0);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_count == 0) return default;
        foreach (var child in Children) child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        Least = Take(1) + Margin.Left + Margin.Right;
        // Widths are rounded to whole pixels on their way.
        var room = availableSize.Width + 0.5;
        var width = Take(Math.Min(_count, Most));
        while (_shown > 1 && width > room) width = Take(_shown - 1);
        // One that is longer than the line ends with "…".
        if (width > room) Children[0].Measure(new Size(Math.Max(0, Children[0].DesiredSize.Width - (width - availableSize.Width)), availableSize.Height));
        return new Size(Math.Min(width, availableSize.Width), Children.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (var child in Children)
        {
            var shows = Children.IndexOf(child) < _shown || child == More;
            child.Arrange(shows ? new Rect(x, 0, child.DesiredSize.Width, finalSize.Height) : default);
            if (shows) x += child.DesiredSize.Width + Gap;
        }
        return finalSize;
    }
}
