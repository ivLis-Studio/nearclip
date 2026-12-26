using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Windows.System;

namespace Nearclip.App.Views;

// The keyboard. The cursor stays in the search box while the keys work in the list.
public abstract partial class HistoryWindow
{
    /// <summary>A key with the modifiers that were down.</summary>
    readonly record struct KeyPress(VirtualKey Key, bool Ctrl, bool Shift, bool Alt)
    {
        public bool IsPlain => !Ctrl && !Shift && !Alt;
    }

    /// <summary>What the keys are to do with an item that the search is still looking for.</summary>
    readonly Queue<Action> _waiting = [];

    /// <summary>To the next item: 1, to the one before: -1, anything else: 0. Between items next to each other only the arrow keys alone go there.</summary>
    int StepOf(KeyPress press) => press.Key switch
    {
        VirtualKey.Down when !IsRow => 1,
        VirtualKey.Up when !IsRow => -1,
        VirtualKey.Right when IsRow && press.IsPlain => 1,
        VirtualKey.Left when IsRow && press.IsPlain => -1,
        _ => 0,
    };

    /// <summary>It does something with an item, also while the search box has the cursor.</summary>
    bool IsForItems(KeyPress press) => press.Key == VirtualKey.Enter || StepOf(press) != 0 || (press.Ctrl && press.Key is VirtualKey.K or VirtualKey.P or VirtualKey.Space or
        VirtualKey.Delete or VirtualKey.Back or >= VirtualKey.Number1 and <= VirtualKey.Number9 or >= VirtualKey.NumberPad1 and <= VirtualKey.NumberPad9);

    void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && (_draggingOut || _escIsSpent))
        {
            _escIsSpent = e.Handled = true;
            return;
        }
        var focused = FocusManager.GetFocusedElement(Content.XamlRoot);
        // An open menu or the calendar has keys of its own, which come by here first.
        if (focused is MenuFlyoutItemBase or MenuFlyoutPresenter || (focused is DependencyObject && !Tree.IsWithin(focused, _root))) return;
        if (Model.IsLocked)
        {
            if (e.Key == VirtualKey.Escape) Hide();
            else if (e.Key != VirtualKey.Enter && e.Key != VirtualKey.Space && e.Key != VirtualKey.Tab) e.Handled = true;
            if (e.Key == VirtualKey.Escape) e.Handled = true;
            return;
        }
        // The snippet editor (a dialog in this window) handles its own keys, and so does the one for keywords.
        if (_keepOpen || EditorTakes(e) || HoldTakes(e)) return;
        // A button reached with Tab is pressed.
        if (e.Key is VirtualKey.Enter or VirtualKey.Space && focused is ButtonBase { FocusState: FocusState.Keyboard }) return;
        // One of several choices leads to the next.
        if (e.Key is VirtualKey.Left or VirtualKey.Right && focused is RadioButton { FocusState: FocusState.Keyboard })
        {
            e.Handled = FocusBeside(focused, e.Key == VirtualKey.Right ? 1 : -1);
            return;
        }
        if (_typing is { NeedsKeys: true }) return;
        // Enter that is still down, as it has just closed a dialog, chooses nothing.
        if (e.Key == VirtualKey.Enter && e.KeyStatus.WasKeyDown)
        {
            e.Handled = true;
            return;
        }
        // What can be read in the search box counts: a letter typed a moment ago, and a syllable that is still being put together (DESIGN.md §10.2).
        if (focused is TextBox search) Find(search.Text);
        // AltGr types a character, and comes as Ctrl and Alt.
        var press = new KeyPress(e.Key, Keyboard.IsDown(VirtualKey.Control) && !Keyboard.IsDown(VirtualKey.RightMenu), IsMeant(VirtualKey.Shift), IsMeant(VirtualKey.Menu));
        if (_isStale && IsForItems(press)) _waiting.Enqueue(() => Do(press));
        else if (!Do(press)) return;
        e.Handled = true;
    }

    /// <summary>An editor that stands in the window itself has the keys.</summary>
    private protected virtual bool EditorTakes(KeyRoutedEventArgs e) => false;

    void Root_PreviewKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) _escIsSpent = false;
    }

    /// <summary>False: the key has no meaning here.</summary>
    bool Do(KeyPress press)
    {
        // Something was chosen, or a dialog has the keys by now.
        if (_busy || _keepOpen) return true;
        if (StepOf(press) is not 0 and var step)
        {
            Move(step);
            return true;
        }
        var (key, ctrl, shift, alt) = press;
        var focused = FocusManager.GetFocusedElement(Content.XamlRoot);
        var inSearch = focused is TextBox;
        var selected = _list.SelectedItem as ClipItem;
        var folder = _list.SelectedItem as FolderRow;
        // In an empty search box the keys that move or write nothing are for the list.
        var forList = inSearch ? _query.Length == 0 : focused is ListViewItem;
        switch (key)
        {
            case VirtualKey.Escape when Picking:
                StopPicking();
                break;
            case VirtualKey.Escape when IsAround:
                EndAround();
                break;
            case VirtualKey.Escape:
                Hide();
                break;
            case VirtualKey.PageDown or VirtualKey.PageUp when ctrl:
                ChangePlace(key == VirtualKey.PageDown ? 1 : -1);
                break;
            case VirtualKey.Enter when Picking:
                CopyPicked(other: alt);
                break;
            case VirtualKey.Enter when folder is not null:
                Toggle(folder);
                break;
            case VirtualKey.Enter:
                if ((selected ?? _flat.FirstOrDefault()) is { } target) Choose(target, other: alt, plain: shift);
                break;
            case VirtualKey.Space when folder is not null && forList:
                Toggle(folder);
                break;
            case VirtualKey.Left or VirtualKey.Right when folder is not null && forList:
                if (folder.IsOpen != (key == VirtualKey.Right)) Toggle(folder);
                break;
            // To the folder an item is in, as in a tree.
            case VirtualKey.Left when selected is { Folder.Length: > 0 } && forList && RowOf(selected.Folder) is { } parent:
                GoTo(parent);
                break;
            case VirtualKey.F2 when folder is not null:
                RenameFolder(folder.Name);
                break;
            case VirtualKey.Space when ctrl || (Picking && (!inSearch || _query.Length == 0)):
                if (selected is not null) Pick(selected);
                break;
            case VirtualKey.Space when selected is not null && forList:
                ViewLarge(selected);
                break;
            case VirtualKey.A when ctrl && Picking && (!inSearch || _query.Length == 0):
                PickAll();
                break;
            // What was just deleted comes first, also before the text in the search box.
            case VirtualKey.Z when ctrl && Model.UndoDeletion():
                break;
            case VirtualKey.Z when ctrl && _query.Length == 0 && Model.Replaced is not null:
                PutBackReplaced();
                break;
            case VirtualKey.F when ctrl:
                _search.Focus(FocusState.Keyboard);
                break;
            case VirtualKey.P when ctrl:
                if (selected is not null) Model.TogglePin(selected);
                break;
            case VirtualKey.K when ctrl:
                if (selected is not null) EditKeywords(selected);
                break;
            case VirtualKey.Delete when Picking && (ctrl || !inSearch || _query.Length == 0):
            case VirtualKey.Back when Picking && ctrl:
                DeletePicked();
                break;
            case VirtualKey.Delete or VirtualKey.Back when ctrl:
            case VirtualKey.Delete when !inSearch || _query.Length == 0:
                DeleteRow();
                break;
            case >= VirtualKey.Number1 and <= VirtualKey.Number9 when ctrl:
                ChooseIndex(key - VirtualKey.Number1, alt);
                break;
            case >= VirtualKey.NumberPad1 and <= VirtualKey.NumberPad9 when ctrl:
                ChooseIndex(key - VirtualKey.NumberPad1, alt);
                break;
            default:
                // Typing goes to the search from the list, too, which has the focus after a click.
                if (!ctrl && !alt && focused is ListViewItem && IsCharacter(key)) _search.Focus(FocusState.Programmatic);
                return false;
        }
        return true;
    }

    /// <summary>Letters, digits and punctuation keys, and VK_PACKET, which the touch keyboard sends for every character.</summary>
    static bool IsCharacter(VirtualKey key) =>
        key is >= VirtualKey.Number0 and <= VirtualKey.Number9 or >= VirtualKey.A and <= VirtualKey.Z or >= VirtualKey.NumberPad0 and <= VirtualKey.Divide ||
        (int)key is >= 0xBA and <= 0xE2 or 0xE7;

    /// <summary>Deletes the current item or folder. The selection goes on to the next row, so that several can be deleted one by one.</summary>
    void DeleteRow()
    {
        if (_list.SelectedItem is not { } row) return;
        var at = _rows.IndexOf(row);
        // Before the row is gone, as a search only hears of that a moment later.
        if (_rows.Count > 1) SelectRow(_rows[at + 1 < _rows.Count ? at + 1 : at - 1]);
        if (row is ClipItem item) Model.Delete(item);
        else if (row is FolderRow folder) Model.RemoveFolder(folder.Name);
    }

    void ChooseIndex(int i, bool other)
    {
        // The numbers do not show while items are being selected.
        if (!Picking && i >= 0 && i < _flat.Count) Choose(_flat[i], other);
    }
}
