using Microsoft.UI.Xaml.Input;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Windows.System;

namespace Nearclip.App.Views;

// The shortcut whose modifier keys stay down (DESIGN.md §12.5): its letter goes from item to item, and letting go chooses the one that is selected then.
public abstract partial class HistoryWindow
{
    /// <summary>Letting go chooses the selected item.</summary>
    private protected bool _willChoose;

    /// <summary>What letting go does with it, as the settings say. A list for pasting in order only takes the item.</summary>
    private protected static bool HoldPastes => Model.Settings.PasteAfterChoosing && !Host.InOrder.IsCollecting;

    /// <summary>To the next item, or to the one before.</summary>
    internal void Browse(int way)
    {
        // Not behind a question, and not while several items are being selected.
        if (!IsOpen || _busy || _keepOpen || _keywords is not null || Picking || Model.IsLocked) return;
        if (_isStale)
        {
            _waiting.Enqueue(() => Browse(way));
            return;
        }
        var at = _list.SelectedItem is { } current ? _rows.IndexOf(current) : -1;
        // The row of a folder is no item.
        var next = way > 0 ? _rows.Skip(at + 1).OfType<ClipItem>().FirstOrDefault() : _rows.Take(at).OfType<ClipItem>().LastOrDefault();
        if ((next ?? _list.SelectedItem) is not ClipItem item) return;
        GoTo(item, _willChoose ? "" : ". " + Loc.S(HoldPastes ? "HoldPaste" : "HoldCopy"));
        _willChoose = true;
        ShowNews();
    }

    /// <summary>The keys are up.</summary>
    internal void LetGo()
    {
        if (_isStale && IsOpen) _waiting.Enqueue(LetGo);
        else if (_willChoose)
        {
            StopChoosing();
            if (_list.SelectedItem is ClipItem item) Choose(item);
        }
    }

    /// <summary>The user goes on with the mouse or in another window, and letting go means nothing any more.</summary>
    void StopChoosing()
    {
        if (!_willChoose) return;
        _willChoose = false;
        ShowNews();
    }

    /// <summary>The arrow keys do the same as the letter. Those that belong to Windows together with the keys of the shortcut, like Win+Alt+↓ in Windows 11, do not come here.</summary>
    bool HoldTakes(KeyRoutedEventArgs e)
    {
        var way = e.Key switch { VirtualKey.Down or VirtualKey.Right => 1, VirtualKey.Up or VirtualKey.Left => -1, _ => 0 };
        if (way == 0 || !Host.HoldsHistoryKeys) return false;
        // One that stays down counts once.
        if (!e.KeyStatus.WasKeyDown) Browse(way);
        return e.Handled = true;
    }

    /// <summary>The user holds this key for a click or for Enter, and not because it belongs to the shortcut.</summary>
    static bool IsMeant(VirtualKey key) => Keyboard.IsDown(key) && !Host.HoldsHistoryKeys;
}
