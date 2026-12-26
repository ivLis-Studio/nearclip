using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Pasting in order (DESIGN.md §9.1): what is copied while a list is open goes into it, and every paste in any app takes the next
/// item. The clipboard only holds a promise of that item, so Windows says when an app takes it. Whether that was a paste, the keys and
/// the mouse tell at that moment, and later that the next one is coming. UI thread only.</summary>
internal sealed class PasteInOrder : ICopyList
{
    static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(10);
    static readonly TimeSpan CloseAfter = TimeSpan.FromSeconds(1.5);

    readonly AppModel _model;
    readonly ClipboardService _clipboard;
    readonly DispatcherQueue _ui;
    readonly DispatcherQueueTimer _look, _close;
    readonly PasteGesture _gesture = new();
    /// <summary>The history item that was on the clipboard before.</summary>
    string? _earlier;
    /// <summary>The item of the list that is on the clipboard.</summary>
    QueuedClip? _held;
    /// <summary>Since when it has been there. Null: it was taken off (PROTOCOL.md §14.8).</summary>
    long? _heldSince;
    bool _putting;
    IntPtr _front;
    int _looks;
    /// <summary>How many items were done when <see cref="FirstPieces"/> were added.</summary>
    int _doneBefore;

    /// <summary>The open list; null: pasting works as always.</summary>
    public PasteQueue? Queue { get; private set; }

    /// <summary>So many pieces of a text are in the list, because it had more than there is room for. Until the next paste (DESIGN.md §11.8).</summary>
    public int? FirstPieces { get; private set; }

    /// <summary>The list has a use for what is copied. Once everything is pasted only the card is still there for a moment, and the last item
    /// until the app is through with it.</summary>
    public bool IsCollecting => Queue is { State: not PasteQueueState.Done } or { IsBusy: true };

    public event Action? Changed;

    static long Now => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    public PasteInOrder(AppModel model, ClipboardService clipboard, DispatcherQueue ui)
    {
        _model = model;
        _clipboard = clipboard;
        _clipboard.Taken += OnTaken;
        _ui = ui;
        _look = ui.CreateTimer();
        _look.Interval = LookEvery;
        _look.Tick += (_, _) => OnLook();
        _close = ui.CreateTimer();
        _close.IsRepeating = false;
        _close.Interval = CloseAfter;
        _close.Tick += (_, _) => End();
    }

    // ------------------------------------------------------------------ the list

    /// <summary>The shortcut and the menu of the tray icon: opens an empty list, or ends the open one.</summary>
    public void Toggle()
    {
        if (Queue is null) Start([]);
        else End();
    }

    /// <summary>Opens a list with these items of the history, or adds them to the open one.</summary>
    public void Start(IEnumerable<ClipItem> items)
    {
        var queue = Open();
        foreach (var item in items)
            if (FromHistory(item.Clip) is { } clip && !queue.Add(clip, Now))
            {
                // More than fit. Nothing else is on the clipboard, so the list goes on with those that did.
                queue.Continue(Now);
                break;
            }
        Update();
    }

    /// <summary>The same with the lines or cells of a text, one paste each (DESIGN.md §11.8).</summary>
    public void StartSplit(ClipItem item)
    {
        var (sc, pieces) = (item.Clip, _model.Pieces(item));
        if (sc.IsExpired(Clock.NowMs()) || pieces.Count == 0) return;
        var queue = Open();
        var added = queue.AddPieces(pieces.Select(text => new QueuedClip(new Clip(Ids.New(), Clock.NowMs(), "", "text", Text: text, Sensitive: sc.Clip.Sensitive), ContentKey.Text(text),
            expiresAt: sc.Clip.IsSensitive ? sc.ExpiresAt : null)), Now);
        (FirstPieces, _doneBefore) = (added > 0 && added < pieces.Count ? added : null, queue.DoneCount);
        Update();
    }

    PasteQueue Open()
    {
        if (Queue is not null) return Queue;
        _earlier = _model.HandOverClipboard();
        _held = null;
        _clipboard.List = this;
        _look.Start();
        return Queue = new PasteQueue(Now);
    }

    /// <summary>An item of the history with a copy of its content.</summary>
    QueuedClip? FromHistory(StoredClip sc)
    {
        if (sc.IsExpired(Clock.NowMs())) return null;
        var clip = _model.Filled(_model.Node.WithFormats(sc).Clip);
        var picture = clip.IsImage ? Task.Run(() => _model.Node.ReadBlob(sc.Id) ?? throw new IOException("the picture is gone")) : null;
        return new QueuedClip(clip, ContentKey.Of(clip) ?? clip.Id, picture, clip.IsSensitive ? sc.ExpiresAt : null);
    }

    /// <summary>What the user does on the card.</summary>
    public void Do(Action<PasteQueue, long> action)
    {
        if (Queue is null) return;
        action(Queue, Now);
        Update();
    }

    /// <summary>Ends the list. The clipboard gets back what it held before.</summary>
    public void End()
    {
        if (Queue is null) return;
        _look.Stop();
        _close.Stop();
        _clipboard.List = null;
        _clipboard.Prepare(null);
        Queue = null;
        FirstPieces = null;
        Changed?.Invoke();
        _ = GiveBackAsync();
    }

    void Update()
    {
        if (Queue?.DoneCount != _doneBefore) FirstPieces = null;
        if (Queue is { State: PasteQueueState.Done })
        {
            if (!_close.IsRunning) _close.Start();
        }
        else _close.Stop();
        if (Queue is { Next: null, IsBusy: false }) _ = GiveBackAsync();
        if (Queue is { Next: QueuedClip next, IsBusy: true }) _clipboard.Prepare(next);
        PutNext();
        Changed?.Invoke();
    }

    /// <summary>What was on the clipboard before comes back, if that is known (DESIGN.md §8.3). Otherwise the last item stays, now with its
    /// content and like any other copy. What did not come from the list is left alone, and sensitive text that is off the clipboard stays
    /// off.</summary>
    async Task GiveBackAsync()
    {
        if (_held is not { } last) return;
        var isThere = _heldSince is not null;
        _held = null;
        try
        {
            if (await _model.PutBackAsync(_earlier)) return;
            if (last.IsOver) _clipboard.Withdraw();
            else if (isThere) await _clipboard.WriteAsync(last.Clip, last.Picture is { } picture ? await picture : null, always: true);
        }
        catch (Exception e) { Log.Write("paste in order: could not restore the clipboard: " + e.Message); }
    }

    // ------------------------------------------------------------------ the clipboard

    /// <summary>Puts what the list wants on the clipboard, one item at a time. Another program can keep it busy for a moment.</summary>
    async void PutNext()
    {
        if (_putting) return;
        _putting = true;
        while (Queue is { Wanted: QueuedClip item } queue)
        {
            try
            {
                if (await _clipboard.PromiseAsync(item, () => Queue == queue && queue.Wanted == item, () =>
                    {
                        // What was pressed until now was pressed before the item was there.
                        Look();
                        queue.Put(Now);
                        // Promised again because an app read it, the item has been there all the time.
                        if (_held != item) _heldSince = null;
                        _heldSince ??= Now;
                        _held = item;
                    })) continue;
            }
            catch (Exception e)
            {
                Log.Write("paste in order: an item cannot be pasted: " + e.Message);
                Do((q, now) => q.Remove(item, now));
                continue;
            }
            // V follows Ctrl soon.
            await Task.Delay(10);
        }
        _putting = false;
    }

    void OnTaken(bool all)
    {
        if (Queue is not { } queue) return;
        Look();
        _gesture.InputAt = Now - Native.SinceInput();
        if (_gesture.IsHidden) _gesture.Acted(_gesture.InputAt, inFront: Native.ProcessOf(Native.GetOpenClipboardWindow()) == Native.ProcessOf(_front));
        // A browser has a lot to do in its first minute, and what it does for the first time takes longer.
        (_gesture.IsBrowser, _gesture.IsNew) = (Native.IsBrowser(_front), Native.AgeOf(_front) < 60_000);
        // The app is waiting for the content. The card can show the paste a moment later.
        if (queue.Asked(_gesture, all, Now)) _ui.TryEnqueue(Update);
    }

    void OnLook()
    {
        Look();
        if (Native.GetForegroundWindow() is var front && front != _front)
        {
            _front = front;
            _gesture.IsHidden = front != IntPtr.Zero && Native.HasMoreRights(front);
        }
        if (Queue is not { } queue) return;
        var news = queue.Pressed(_gesture, Now);
        if (queue.IsThrough(_gesture, Now))
        {
            queue.Settle();
            news = true;
        }
        if (queue.IsIdle(Now)) End();
        else if (queue.Tick(_gesture, Now) || (++_looks % 60 == 0 && DropSensitive(queue)) || news) Update();
    }

    /// <summary>Sensitive text is gone ten minutes after it was copied, here like everywhere else, and it stays on the clipboard for three
    /// minutes at most (PROTOCOL.md §12.6, §14.8). True: something changed.</summary>
    bool DropSensitive(PasteQueue queue)
    {
        if (queue.RemoveAll(i => ((QueuedClip)i).IsOver)) return true;
        if (queue is not { State: PasteQueueState.Ready, Wanted: null, IsBusy: false } || _held is not { Clip.IsSensitive: true } ||
            _heldSince is not { } since || Now - since < ClipboardService.ClearAfterMs || !_clipboard.ClearsSensitive() || !_clipboard.Withdraw()) return false;
        _heldSince = null;
        queue.Withdrawn();
        return true;
    }

    void Look()
    {
        static KeyLook Key(int code)
        {
            // The lowest bit: pressed since somebody asked last.
            var state = Native.GetAsyncKeyState(code);
            return new(state < 0, (state & 1) != 0);
        }
        var swapped = Native.GetSystemMetrics(Native.SM_SWAPBUTTON) != 0;
        var left = Key(swapped ? Native.VK_RBUTTON : Native.VK_LBUTTON);
        var right = Key(swapped ? Native.VK_LBUTTON : Native.VK_RBUTTON);
        // A click on the card or in the history pastes nothing, and only a terminal pastes with the right button.
        var elsewhere = (left.Down || left.Pressed) && !PointsAtNearclip();
        var terminal = (right.Down || right.Pressed) && IsTerminal(Native.GetForegroundWindow());
        _gesture.Look(Key(Native.VK_CONTROL), Key('V'), Key(Native.VK_SHIFT), Key(Native.VK_INSERT),
            new((elsewhere && left.Down) || (terminal && right.Down), (elsewhere && left.Pressed) || (terminal && right.Pressed)),
            new(left.Down || right.Down, left.Pressed || right.Pressed), Now);
    }

    static bool PointsAtNearclip()
    {
        Native.GetCursorPos(out var pointer);
        return Native.ProcessOf(Native.WindowFromPoint(pointer)) == Environment.ProcessId;
    }

    static bool IsTerminal(IntPtr window) => Native.ClassOf(window) is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS" or "PuTTY" or "mintty";

    // ------------------------------------------------------------------ copies

    void ICopyList.Add(QueuedClip item)
    {
        if (Queue is null) return;
        if (!Queue.Add(item, Now)) _held = null;
        Update();
    }

    void ICopyList.LeaveOut(bool files)
    {
        if (Queue is null) return;
        Queue.LeaveOut(files, Now);
        _held = null;
        Update();
    }

    void ICopyList.Emptied() => Do((queue, now) => queue.Continue(now));

    /// <summary>A copy from the history goes into the list like any other. A code that the user accepted is needed right now, so it goes on
    /// the clipboard.</summary>
    public async Task<bool> WriteAsync(Clip clip, byte[]? blob)
    {
        if (Queue is not { } queue) return false;
        if (!clip.IsCode && queue.Add(new QueuedClip(clip, ContentKey.Of(clip) ?? clip.Id, blob is null ? null : Task.FromResult(blob)), Now))
        {
            Update();
            return true;
        }
        if (!await _clipboard.WriteAsync(clip, blob, always: true)) return false;
        ((ICopyList)this).LeaveOut(files: false);
        return true;
    }

    /// <summary>The shortcut of a pinned item (DESIGN.md §9.2) while the list has something to paste: the item goes in front, is pasted with
    /// <paramref name="press"/>, and the list goes on. False: the list has no use for it.</summary>
    public async Task<bool> PasteFirstAsync(StoredClip sc, Func<Task<bool>> press)
    {
        if (Queue is not { Next: not null } queue || FromHistory(sc) is not { } item || !queue.AddNext(item, Now)) return false;
        Update();
        for (var i = 0; i < 40 && _held != item; i++) await Task.Delay(25);
        if (!await press()) return true;
        // An app that has not taken it by now does not, or it cannot be noticed.
        for (var i = 0; i < 40 && queue.Next == item; i++) await Task.Delay(25);
        if (Queue == queue && queue.Next == item) Do((q, now) => q.Skip(now));
        return true;
    }
}
