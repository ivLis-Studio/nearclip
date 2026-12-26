using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Windows.System;

namespace Nearclip.App.Views;

// What can be done with an item, and with several at once.
public abstract partial class HistoryWindow
{
    // ------------------------------------------------------------------ copying and pasting (DESIGN.md §10.5)

    /// <summary>What the user does with an item as a rule, or just this once the other one.</summary>
    /// <param name="plain">Without its formats (DESIGN.md §8.1).</param>
    public void Choose(ClipItem item, bool other = false, bool plain = false) =>
        Take(item, Model.Settings.PasteAfterChoosing != other, plain ? () => Model.CopyPlainAsync(item) : null);

    /// <summary>Copies an item and closes the history. Then it is pasted, or the item has said before that it is copied.</summary>
    /// <param name="copy">Another way to copy it; null: as it is.</param>
    public async void Take(ClipItem item, bool pastes, Func<Task<bool>>? copy = null)
    {
        // A double click comes a second time when the window is about to go.
        if (_busy || !IsOpen || Model.IsLocked) return;
        _busy = true;
        IClipView? view = null;
        try
        {
            // The large view can have it from before a change.
            item = _flat.Find(i => i.Ids.Contains(item.Id)) ?? item;
            SelectRow(item);
            await Host.TakeAsync(copy ?? (() => Model.CopyAsync(item)), pastes, () => view = SayCopied(item), StepAside);
        }
        finally { _busy = false; }
        await _going;
        view?.ShowCopied(false);
    }

    IClipView? SayCopied(ClipItem item)
    {
        _list.UpdateLayout();
        var view = (_list.ContainerFromItem(item) as ListViewItem)?.ContentTemplateRoot as IClipView;
        view?.ShowCopied(true);
        Narration.Say(_list, Loc.S("Copied"));
        return view;
    }

    void List_ItemClick(object sender, ItemClickEventArgs e)
    {
        // Once the list is through with the click, as it is built anew.
        if (e.ClickedItem is FolderRow folder) DispatcherQueue.TryEnqueue(() => Toggle(folder));
        if (e.ClickedItem is not ClipItem item) return;
        if (ClickSelects) ClickToPick(item, tapped: false);
        else Choose(item, other: IsMeant(VirtualKey.Menu));
    }

    /// <summary>A right click, a long press or the menu key on a row.</summary>
    void List_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (Tree.Around(e.OriginalSource).OfType<ListViewItem>().FirstOrDefault() is not { } row) return;
        var menu = row.Content switch { ClipItem item => ClipMenu.For(item), FolderRow folder => ClipMenu.For(folder), _ => null };
        if (menu is null) return;
        menu.Closed += (_, _) => KeepCursor();
        if (e.TryGetPosition(row, out var pointer))
        {
            // A right click gives the focus to the row, which can be gone when the menu gives it back. The search is still there.
            _search.Focus(FocusState.Programmatic);
            menu.ShowAt(row, pointer);
        }
        else menu.ShowAt(row);
        e.Handled = true;
    }

    /// <summary>The menu of a row has given the focus back. When the row that had it is gone, Windows has taken the first button of the window instead.</summary>
    void KeepCursor()
    {
        if (!IsInFront) return;
        var isLost = FocusManager.GetFocusedElement(Content.XamlRoot) switch
        {
            null or ButtonBase => true,
            ListViewItem row => _list.IndexFromContainer(row) < 0,
            _ => false,
        };
        if (isLost) PutCursor();
    }

    /// <summary>Brings back what another device replaced on the clipboard (DESIGN.md §8.3).</summary>
    async void PutBackReplaced()
    {
        if (await Model.UndoReplacedAsync()) Model.Show(Loc.S("ClipboardRestored"), NoticeTone.Success);
    }

    private protected void Undo_Click(object sender, RoutedEventArgs e)
    {
        PutBackReplaced();
        _search.Focus(FocusState.Programmatic);
    }

    private protected void TakeBack_Click(object sender, RoutedEventArgs e)
    {
        Model.UndoDeletion();
        _search.Focus(FocusState.Programmatic);
    }

    /// <summary>Shows what was deleted, for as long as that can be taken back. Screen readers say it once.</summary>
    private protected static void SayDeleted(TextBlock line)
    {
        if (Model.DeletedText is { } deleted && deleted != line.Text) Narration.Say(line, deleted + " " + Loc.S("ClipboardUndo") + ": Ctrl+Z");
        line.Text = Model.DeletedText ?? "";
    }

    // ------------------------------------------------------------------ several items at once (DESIGN.md §8.2)

    /// <summary>The items being selected, by the ids of their clips and in the order they were chosen; null: not selecting. The
    /// selection of the list stays what the arrow keys move.</summary>
    List<string>? _picks;
    (ClipItem? Item, bool Tapped, long At) _lastClick;

    public bool Picking => _picks is not null;

    /// <summary>1 to 9 for the first items, which are chosen with Ctrl and that number; 0 for the others.</summary>
    internal int NumberOf(ClipItem item) => _flat.FindIndex(0, Math.Min(9, _flat.Count), i => i == item) + 1;

    /// <summary>1 for the item that was selected first; 0: it is not selected.</summary>
    public int PickNumber(ClipItem item) => (_picks?.FindIndex(item.Ids.Contains) ?? -1) + 1;

    /// <summary>Clicks select with Ctrl or Shift, and all of them once something is being selected.</summary>
    bool ClickSelects => Picking || IsMeant(VirtualKey.Control) || IsMeant(VirtualKey.Shift);

    void List_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // A button in the row does what it is for.
        if (ClickSelects && Tree.Around(e.OriginalSource).TakeWhile(node => node is not ButtonBase).OfType<ListViewItem>().FirstOrDefault() is { Content: ClipItem item })
            ClickToPick(item, tapped: true);
    }

    /// <summary>A click can arrive as Tapped, as ItemClick (the only one a screen reader causes) or as both, which count
    /// once.</summary>
    void ClickToPick(ClipItem item, bool tapped)
    {
        var now = Environment.TickCount64;
        var repeated = _lastClick.Item == item && _lastClick.Tapped != tapped && now - _lastClick.At < 200;
        _lastClick = repeated ? default : (item, tapped, now);
        if (repeated) return;
        if (Keyboard.IsDown(VirtualKey.Shift)) PickUpTo(item);
        else Pick(item);
        // Ctrl+click also takes the list's own selection away, which the arrow keys start from.
        DispatcherQueue.TryEnqueue(() => { if (_flat.Contains(item)) _list.SelectedItem = item; });
    }

    /// <summary>Selects an item or takes it out again; the first one starts selecting.</summary>
    public void Pick(ClipItem item)
    {
        if (Model.IsLocked || !Model.CanSelect(item)) return;
        _picks ??= [];
        if (_picks.RemoveAll(item.Ids.Contains) == 0) _picks.Add(item.Id);
        UpdatePicks();
    }

    /// <summary>Shift+click: everything from the last selected item, or from the current one, to this one.</summary>
    void PickUpTo(ClipItem item)
    {
        var to = _flat.IndexOf(item);
        var from = _picks is { Count: > 0 } ? _flat.FindIndex(i => i.Ids.Contains(_picks[^1])) : _list.SelectedItem is ClipItem current ? _flat.IndexOf(current) : to;
        if (Model.IsLocked || to < 0) return;
        if (from < 0) from = to;
        AddPicks(from <= to ? _flat[from..(to + 1)] : Enumerable.Reverse(_flat[to..(from + 1)]));
    }

    /// <summary>Also the items that have no row yet.</summary>
    void PickAll() => AddPicks(Arrange(_items, int.MaxValue).Items);

    void AddPicks(IEnumerable<ClipItem> items)
    {
        var known = (_picks ?? []).ToHashSet();
        var added = items.Where(i => Model.CanSelect(i) && !i.Ids.Any(known.Contains)).Select(i => i.Id).ToList();
        if (added.Count > 0) (_picks ??= []).AddRange(added);
        UpdatePicks();
    }

    void EndPicking()
    {
        if (!Picking) return;
        _picks = null;
        UpdatePicks();
    }

    internal void StopPicking()
    {
        EndPicking();
        _search.Focus(FocusState.Programmatic);
    }

    /// <summary>The selected items in the order they were chosen, without those that are gone or hidden again.</summary>
    internal List<ClipItem> Picked() => (_picks ?? []).Select(Model.History.ItemOf).OfType<ClipItem>().Distinct().Where(Model.CanSelect).ToList();

    /// <summary>The bar with what can be done with them, and the marks of the rows that are built.</summary>
    void UpdatePicks()
    {
        ShowNews();
        if (Picking) _pickBar.Show(Picked());
        foreach (var view in Views) view.ShowPick();
    }

    /// <summary>The selected items are pasted one after another, in the order they were chosen (DESIGN.md §9.1).</summary>
    internal void QueuePicked()
    {
        var items = Picked();
        if (_busy || Model.IsLocked || items.Count == 0) return;
        Host.InOrder.Start(items);
        StepAside();
    }

    /// <summary>The lines or cells of a text are pasted one after another (DESIGN.md §11.8).</summary>
    internal void Split(ClipItem item)
    {
        if (_busy || Model.IsLocked) return;
        Host.InOrder.StartSplit(item);
        StepAside();
    }

    internal async void CopyPicked(bool other)
    {
        if (_busy || Model.IsLocked) return;
        _busy = true;
        try
        {
            if (Model.Settings.PasteAfterChoosing != other && !Host.InOrder.IsCollecting)
            {
                await Host.TakeAsync(() => Model.CopyTogetherAsync(Picked()), pastes: true, () => { }, StepAside);
                return;
            }
            // It stays open to say how many were copied.
            if (await Model.CopyTogetherAsync(Picked())) StopPicking();
        }
        finally { _busy = false; }
    }

    /// <summary>Without a question: it can be taken back (DESIGN.md §9.9).</summary>
    internal void DeletePicked()
    {
        var items = Picked();
        if (items.Count == 0 || Model.IsLocked) return;
        EndPicking();
        Model.Delete(items);
        _search.Focus(FocusState.Programmatic);
    }
}
