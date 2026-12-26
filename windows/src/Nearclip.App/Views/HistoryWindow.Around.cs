using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

// What was copied around an item that a search or a filter has found (DESIGN.md §11.7).
public abstract partial class HistoryWindow
{
    /// <summary>What shows, and how to get to one of its items.</summary>
    /// <param name="Item">The id of a clip.</param>
    sealed record Place(string Query, HistoryFilter Filter, string? Folder, HistoryScope Scope, string Item, int Room);

    /// <summary>What had been found, while the whole history shows around an item of it.</summary>
    Place? _around;
    /// <summary>The item in the middle of the next rows.</summary>
    string? _leadsTo;
    /// <summary>Several filters change at once. The list only hears of all of them together.</summary>
    bool _isAsking;

    internal bool IsAround => _around is not null;

    /// <summary>Looks like a filter that is on, and takes this one away.</summary>
    void MakeBackButton()
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(new FontIcon { Glyph = "\uE76B", FontSize = 9, FontFamily = (FontFamily)Application.Current.Resources["Icons"], Style = Themed.Style("IconIris") });
        content.Children.Add(new TextBlock { Text = Loc.S("AroundBack"), FontSize = 12 });
        (_backButton.Content, _backButton.Padding, _backButton.CornerRadius) = (content, new Thickness(9, 2, 11, 3), new CornerRadius(12));
        Name(_backButton, Loc.S("AroundBack"));
        ToolTipService.SetToolTip(_backButton, "Esc");
        _backButton.Click += (_, _) => EndAround();
    }

    /// <summary>Something keeps the rest of the history away, and the user is not busy with several items.</summary>
    internal bool OffersAround => !Picking && (Searching || Filter != HistoryFilter.All || _scope != HistoryScope.All);

    /// <summary>The whole history with this item in the middle. The filters and the search end.</summary>
    public void ShowAround(ClipItem item)
    {
        if (Model.History.PlaceOf(item.Id) is not { } at) return;
        var found = new Place(_query, Filter, ChosenFolder, _scope, item.Id, _room);
        Go(new Place("", HistoryFilter.All, null, HistoryScope.All, item.Id, at + HistoryList.FirstRoom));
        _around = found;
        Refresh();
        // The menu gives the cursor back to the row that it belongs to, which is gone.
        _search.Focus(FocusState.Programmatic);
    }

    /// <summary>Back to what was found, and to its place in the list.</summary>
    void EndAround()
    {
        if (_around is not { } found) return;
        Go(found);
        _around = null;
        Refresh();
        _search.Focus(FocusState.Programmatic);
    }

    void Go(Place place)
    {
        _isAsking = true;
        _search.Text = _query = place.Query;
        _filter = place.Filter;
        ShowKind(place.Filter, place.Folder);
        SetScope(place.Scope);
        _isAsking = false;
        (_room, _leadsTo, _startsOver) = (place.Room, place.Item, true);
    }
}
