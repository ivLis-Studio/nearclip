using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>In place of the items when there are none, with what helps then.</summary>
public sealed partial class EmptyHistory : UserControl
{
    HistoryWindow? _history;

    public EmptyHistory() => InitializeComponent();

    internal void Attach(HistoryWindow history) => _history = history;

    /// <summary>Only what is needed, next to each other: there is no room for more.</summary>
    public bool IsLow
    {
        get => Parts.Orientation == Orientation.Horizontal;
        set
        {
            Parts.Orientation = value ? Orientation.Horizontal : Orientation.Vertical;
            Parts.Spacing = value ? 16 : 6;
            EmptyGlyph.Visibility = EmptyBody.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            foreach (var button in new[] { EmptyAdd, EmptySnippet, EmptyClear }) button.Margin = new Thickness(0, value ? 0 : 10, 0, 0);
        }
    }

    /// <param name="isFiltered">There may be items that a search or a filter leaves out.</param>
    internal void Show(bool isFiltered, bool offersDevice, bool offersSnippet, bool offersAll)
    {
        EmptyGlyph.Glyph = isFiltered ? "\uE721" : "\uE77F";
        EmptyTitle.Text = Loc.S(isFiltered ? "Empty_NoMatches" : "Empty_Title");
        EmptyBody.Text = Loc.S(isFiltered ? "Empty_TryDifferent" : "Empty_Body");
        foreach (var (button, shows) in new[] { (EmptyAdd, offersDevice), (EmptySnippet, offersSnippet), (EmptyClear, offersAll) })
            button.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
    }

    void Add_Click(object sender, RoutedEventArgs e) => _history?.AddDevice();

    void Snippet_Click(object sender, RoutedEventArgs e) => _history?.NewSnippet();

    void Clear_Click(object sender, RoutedEventArgs e) => _history?.ClearFilters();
}
