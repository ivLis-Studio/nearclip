using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;
using Nearclip.Core;
using Windows.System;

namespace Nearclip.App.Views;

/// <summary>What the search finds, in place of a page (DESIGN.md §12.2).</summary>
internal sealed partial class SettingsPages
{
    List<(SettingsItem Item, Border Card, Button Button)> _found = [];

    /// <summary>Whether there is a row for it on this PC right now.</summary>
    static bool HasRow(SettingsItem item) =>
        item == SettingsItem.Remote ? Model.RemoteAvailable :
        item == SettingsItem.Earlier ? Model.LacksHistory :
        item == SettingsItem.ItemKeys ? ItemsWithKeys().Any() :
        item != SettingsItem.UpdateAuto || Updates.AreHere;

    /// <summary>A card for every setting that was found: those with that name first, then those that are about it.</summary>
    public FrameworkElement Find(string query)
    {
        _found = SettingsSearch.Find(query, SettingsItem.All.Where(HasRow), item => Loc.Plain(item.Title), item => [Loc.Plain(item.Detail), item.Words, Loc.Plain(item.Page.Title)])
            .Select(Result).ToList();
        if (_found.Count == 0)
        {
            var title = Loc.F("SettingsNone", query);
            var none = new StackPanel { Spacing = 6, Margin = new Thickness(0, 150, 0, 0) };
            none.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = Loc.Strong, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
            none.Children.Add(new TextBlock { Text = Loc.S("SettingsNoneInfo"), Style = St("SecondaryText"), TextAlignment = TextAlignment.Center });
            _window.Say(title);
            return none;
        }
        var p = new StackPanel { Spacing = 4 };
        p.Children.Add(Title(Loc.S("GroupSearch")));
        p.Children.Add(Gap());
        foreach (var (_, card, _) in _found) p.Children.Add(card);
        // The focus stays in the search box. This is what Enter opens.
        _window.Say(_found[0].Item.Title + ", " + _found[0].Item.Page.Title);
        return p;
    }

    (SettingsItem, Border, Button) Result(SettingsItem item)
    {
        var title = new TextBlock { Text = item.Title, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var (card, button) = Link(item.Page.Glyph, title, item.Page.Title, item.Title + ", " + item.Page.Title, "SettingsResult", () => _window.Lead(item));
        button.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Down or VirtualKey.Up)) return;
            var next = _found.FindIndex(found => found.Button == button) + (e.Key == VirtualKey.Down ? 1 : -1);
            if (next < 0) _window.FocusSearch();
            else if (next < _found.Count) _found[next].Button.Focus(FocusState.Keyboard);
            e.Handled = true;
        };
        return (item, card, button);
    }

    /// <summary>The first setting that was found opens, or gets the keys. False: there is none.</summary>
    public bool TakeFirst(bool opens)
    {
        if (_found.Count == 0) return false;
        if (opens) _window.Lead(_found[0].Item);
        else _found[0].Button.Focus(FocusState.Keyboard);
        return true;
    }
}
