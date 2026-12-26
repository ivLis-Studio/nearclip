namespace Nearclip.Core;

/// <summary>An item of a <see cref="PasteQueue"/>. What it holds is the app's business.</summary>
public class PasteItem(string key)
{
    /// <summary>What it holds (<see cref="ContentKey"/>), to recognize the same copy.</summary>
    public string Key { get; set; } = key;
    /// <summary>What it takes in memory, in bytes.</summary>
    public virtual long Size => 0;
    /// <summary>Pasted or skipped.</summary>
    public bool IsDone { get; internal set; }
}

public enum PasteQueueState
{
    /// <summary>Nothing has been copied yet.</summary>
    Empty,
    /// <summary>The clipboard holds the next item, or is about to.</summary>
    Ready,
    /// <summary>The next item is not on the clipboard, but something that is not in the list, or nothing.</summary>
    Paused,
    /// <summary>Everything has been pasted.</summary>
    Done,
}

/// <summary>The list for pasting in order (DESIGN.md §9.1): what is next, and what a copy, a paste or a click makes of it. It knows
/// nothing of the system. After every call the app puts <see cref="Wanted"/> on the clipboard, if there is something, and says so with
/// <see cref="Put"/>. Times are milliseconds of any clock that does not go back.</summary>
public sealed class PasteQueue
{
    public const int MaxItems = 50;
    /// <summary>The list has its own copy of every item, so many large pictures would fill the memory.</summary>
    public const long MaxBytes = 256L * 1024 * 1024;
    /// <summary>After a paste the item stays on the clipboard this long after the last request. Windows only tells of the first time a format
    /// is read, and a browser reads it again for the page, up to 0.3 s later on a slow PC. It would get the next item then, or nothing
    /// while that is being put there.</summary>
    const int PastedMs = 500;
    /// <summary>A browser that has only just been started, or needs longer than this until it asks, which takes others 20 ms, is slow with the page, too: that has come 0.6 s after the first
    /// request. When the clipboard changes in between, Chrome and Edge paste nothing at all.</summary>
    const int SlowMs = 100, SlowPastedMs = 1500;
    /// <summary>When the user is about to paste again, the next item is needed. An app still has this long.</summary>
    const int LeastMs = 120;
    /// <summary>With an app that reads every change nobody says when the app in front takes the item. It has this long after the paste keys.</summary>
    const int LeastKeysMs = 300;
    /// <summary>After a request that was no paste: every format was taken, or only some.</summary>
    const int AllTakenMs = 80, SomeTakenMs = 200;
    /// <summary>What is put on the clipboard this soon after a paste follows it directly.</summary>
    const long FollowsMs = PastedMs + 100, SlowFollowsMs = SlowPastedMs + 100;
    /// <summary>A click may have been a paste when no paste keys follow it within this time.</summary>
    const long ClickMs = 1500;
    /// <summary>An app that reads every change asks within this time.</summary>
    const long ReaderMs = 2000;
    const int ReaderTimes = 2;
    const long IdleMs = 600_000;

    readonly List<PasteItem> _items = [];
    /// <summary>The items that are done, in the order they were pasted.</summary>
    readonly List<PasteItem> _done = [];
    /// <summary>What an app looked at last without a paste.</summary>
    (string Key, long At) _lastRead = ("", long.MinValue / 2);
    /// <summary>The item on the clipboard, if it is one of the list, and what has to take its place.</summary>
    PasteItem? _there, _wanted;
    /// <summary>When the item was put on the clipboard, and since when the paste keys are meant for it.</summary>
    long _putAt, _keysFrom;
    /// <summary>An app has asked for the item, and for all of its formats.</summary>
    bool _asked, _all;
    /// <summary>The first and the last request for it, and the last one for the item that was pasted before.</summary>
    long _askedAt, _lastAskedAt, _takenAt = long.MinValue / 2;
    /// <summary>The app is still at it. And it was pasted: the list has gone on, but the item stays there until the app is through.</summary>
    bool _busy, _pasted;
    /// <summary>And that in a slow browser (<see cref="SlowMs"/>).</summary>
    bool _isSlow;
    long _lastUsed, _pressedAt = long.MinValue / 2, _clickedAt = long.MinValue / 2;
    int _reads;
    /// <summary>The app in front hides the keys (<see cref="PasteGesture.IsHidden"/>).</summary>
    bool _hidden;

    public PasteQueue(long now) => _lastUsed = now;

    public IReadOnlyList<PasteItem> Items => _items;
    public int DoneCount => _done.Count;
    /// <summary>The item the next paste takes; null when there is none left.</summary>
    public PasteItem? Next { get; private set; }
    /// <summary>What has to go on the clipboard now; null: the clipboard is as it should be, or an app is still pasting what is there.</summary>
    public PasteItem? Wanted => _pasted ? null : _wanted;
    /// <summary>An app is at the item on the clipboard, until <see cref="IsThrough"/>.</summary>
    public bool IsBusy => _busy;
    /// <summary>The clipboard holds something that is not in the list, or nothing any more. Only the user puts the next item there.</summary>
    public bool IsPaused { get; private set; }
    /// <summary>The copy that was not added was one of files.</summary>
    public bool LeftOutFiles { get; private set; }
    /// <summary>Another app reads every change, so that a request says nothing about a paste. The paste keys do (<see cref="Pressed"/>).</summary>
    public bool HasReader { get; private set; }
    /// <summary>The user may have pasted, and nothing tells: with the mouse while there is such an app, or in one that hides the keys.
    /// <see cref="Skip"/> goes on.</summary>
    public bool NeedsSkip { get; private set; }
    public bool CanStepBack => _done.Count > 0;

    public PasteQueueState State => _items.Count == 0 ? PasteQueueState.Empty : Next is null ? PasteQueueState.Done : IsPaused ? PasteQueueState.Paused : PasteQueueState.Ready;

    /// <summary>Nobody has copied, pasted or clicked for ten minutes.</summary>
    public bool IsIdle(long now) => now - _lastUsed >= IdleMs;

    // ---- the clipboard ----

    /// <summary>Something was copied. False: there is no room, and it stays on the clipboard like anything else that is not added.</summary>
    public bool Add(PasteItem item, long now)
    {
        Replaced();
        _lastUsed = now;
        // An app that reads the clipboard may also put back what it read, cleaned up perhaps. Added again each time, the list would never end.
        var echo = item.Key == _lastRead.Key && now - _lastRead.At <= ReaderMs;
        // The same again is one copy: Ctrl+C pressed twice, or a screenshot tool that sets its picture twice.
        if (echo || (_items.Count > 0 && _items[^1] is { IsDone: false } last && last.Key == item.Key))
        {
            // What that app put there is the right thing. Replaced, it would only do it again.
            if (echo && HasReader && !IsPaused && item.Key == Next?.Key) return true;
            Resume();
            return true;
        }
        if (!MakeRoom(item.Size))
        {
            LeaveOut(files: false, now);
            return false;
        }
        _items.Add(item);
        Next ??= item;
        Resume();
        return true;
    }

    /// <summary>Puts an item in front of the next one, to be pasted now: a shortcut for a pinned item was pressed (DESIGN.md §9.2).</summary>
    public bool AddNext(PasteItem item, long now)
    {
        _lastUsed = now;
        if (!MakeRoom(item.Size)) return false;
        _items.Insert(Next is null ? _items.Count : _items.IndexOf(Next), item);
        Next = item;
        Resume();
        return true;
    }

    /// <summary>Adds the pieces of a text (DESIGN.md §11.8). Nobody has copied them one by one, so two that are the same are two items.</summary>
    /// <returns>How many there was room for, from the first one on.</returns>
    public int AddPieces(IEnumerable<PasteItem> pieces, long now)
    {
        _lastUsed = now;
        var added = 0;
        foreach (var piece in pieces)
        {
            if (!MakeRoom(piece.Size)) break;
            _items.Add(piece);
            Next ??= piece;
            added++;
        }
        Resume();
        return added;
    }

    /// <summary>Items that are done make room for new ones, the oldest first.</summary>
    bool MakeRoom(long size)
    {
        if (size > MaxBytes) return false;
        while (_items.Count >= MaxItems || _items.Sum(i => i.Size) + size > MaxBytes)
        {
            if (_done.Count == 0) return false;
            _items.Remove(_done[0]);
            _done.RemoveAt(0);
        }
        return true;
    }

    /// <summary>Something that is not added was copied: a password, files, a verification code. It stays on the clipboard.</summary>
    public void LeaveOut(bool files, long now)
    {
        Replaced();
        _lastUsed = now;
        LeftOutFiles = files;
        IsPaused = Next is not null;
        _wanted = null;
    }

    /// <summary>The next item was taken off the clipboard, where sensitive text does not stay for long (PROTOCOL.md §14.8).</summary>
    public void Withdrawn()
    {
        Replaced();
        IsPaused = Next is not null;
        _wanted = null;
    }

    /// <summary>Puts the next item back in place of what was not added.</summary>
    public void Continue(long now)
    {
        _lastUsed = now;
        Resume();
    }

    void Resume()
    {
        IsPaused = LeftOutFiles = false;
        _wanted = Next;
    }

    /// <summary>The item is gone from the clipboard, whoever was at it.</summary>
    void Replaced()
    {
        _there = null;
        _busy = _pasted = false;
    }

    /// <summary><see cref="Wanted"/> is on the clipboard.</summary>
    public void Put(long now)
    {
        (_there, _wanted) = (_wanted, null);
        _putAt = now;
        // The paste keys that made room for this item can be down already.
        _keysFrom = now - _takenAt <= (_isSlow ? SlowFollowsMs : FollowsMs) ? _takenAt : now;
        _asked = _busy = _pasted = _isSlow = false;
    }

    /// <summary>An app asks for a format of the item on the clipboard.</summary>
    /// <param name="all">Every format has been asked for now.</param>
    /// <returns>Whether there is something new to show: that is a paste, and the list has gone on, or it may be one.</returns>
    public bool Asked(PasteGesture gesture, bool all, long now)
    {
        if (_there is null) return false;
        // A slow app asks late. What reads every change was there before it, or is known already.
        var isPaste = _pasted || gesture.IsPaste(_keysFrom, _putAt, now) || (!_asked && _reads == 0 && gesture.IsLatePaste(_putAt, now));
        var isFirst = !_asked;
        if (isFirst) _askedAt = now;
        (_asked, _busy, _all, _lastAskedAt) = (true, true, all, now);
        if (HasReader || !isPaste)
        {
            _lastRead = (_there.Key, now);
            if (NeedsSkip || Next is null || !gesture.MayBePaste(_putAt, now)) return false;
            return NeedsSkip = true;
        }
        // One paste can ask for several formats.
        if (_pasted || Next != _there) return false;
        _isSlow = gesture.IsBrowser && (gesture.IsNew || (isFirst && gesture.KeysAt > _keysFrom && now - gesture.KeysAt > SlowMs));
        Pasted(now);
        return true;
    }

    /// <summary>For when another app reads every change: the paste keys say that the item is pasted. True: the list has gone on.</summary>
    public bool Pressed(PasteGesture gesture, long now)
    {
        if (!HasReader || IsPaused || _wanted is not null || Next is null) return false;
        _clickedAt = gesture.ButtonAt;
        if (gesture.KeysAt <= _putAt) return false;
        _pressedAt = gesture.KeysAt;
        Pasted(now);
        return true;
    }

    void Pasted(long now)
    {
        _busy = _pasted = true;
        NeedsSkip = false;
        _lastUsed = now;
        _reads = 0;
        GoOn();
    }

    /// <summary>Whether the app has what it wanted, so that something else can take the place of the item.</summary>
    public bool IsThrough(PasteGesture gesture, long now)
    {
        if (!_busy) return false;
        if (!_pasted) return now - _lastAskedAt >= (_all ? AllTakenMs : SomeTakenMs);
        // Requests say nothing about the app in front when another one reads everything. The keys do.
        var (since, least) = HasReader ? (_pressedAt, LeastKeysMs) : (_lastAskedAt, LeastMs);
        return now - since >= (gesture.IsComing(since, now, _isSlow) ? least : _isSlow ? SlowPastedMs : PastedMs);
    }

    /// <summary>The app is through. After a paste the next item takes its place. Anything else was an app that looks at every change: the item
    /// is promised again, but not without end.</summary>
    public void Settle()
    {
        if (!_busy) return;
        _busy = false;
        if (_pasted)
        {
            _pasted = false;
            _takenAt = _lastAskedAt;
            return;
        }
        if (HasReader || IsPaused || _wanted is not null || Next is null) return;
        _reads = _askedAt - _putAt <= ReaderMs ? _reads + 1 : 0;
        if (_reads >= ReaderTimes) HasReader = true;
        else _wanted = Next;
    }

    /// <summary>For the passing of time. True: there is something new to show.</summary>
    public bool Tick(PasteGesture gesture, long now)
    {
        if (IsPaused || _wanted is not null || Next is null) return false;
        var before = (HasReader, NeedsSkip);
        // In an app that shows the keys they tell again.
        if (_hidden && !gesture.IsHidden) NeedsSkip = false;
        _hidden = gesture.IsHidden;
        if (HasReader && !_asked && now - _putAt > ReaderMs)
        {
            // The app that read every change is gone.
            HasReader = false;
            NeedsSkip &= _hidden;
            _reads = 0;
        }
        else if (HasReader && (_hidden || (_clickedAt > _putAt && _pressedAt <= _putAt && now - _clickedAt >= ClickMs))) NeedsSkip = true;
        return before != (HasReader, NeedsSkip);
    }

    // ---- the card ----

    /// <summary>The next item counts as done without a paste.</summary>
    public void Skip(long now)
    {
        if (Next is null) return;
        _lastUsed = now;
        GoOn();
    }

    void GoOn()
    {
        var at = _items.IndexOf(Next!);
        Next!.IsDone = true;
        _done.Add(Next);
        Next = FirstFrom(at);
        if (Next is null) _wanted = null;
        else Resume();
    }

    /// <summary>The first item from here on that is not done. After the last one it starts over, for items a jump left behind.</summary>
    PasteItem? FirstFrom(int index) => _items.Skip(index).Concat(_items.Take(index)).FirstOrDefault(i => !i.IsDone);

    /// <summary>The item that was pasted or skipped last is next again.</summary>
    public void StepBack(long now)
    {
        if (_done.Count > 0) Jump(_done[^1], now);
    }

    /// <summary>Makes any item the next one.</summary>
    public void Jump(PasteItem item, long now)
    {
        if (!_items.Contains(item)) return;
        _lastUsed = now;
        if (item == Next && !IsPaused) return;
        item.IsDone = false;
        _done.Remove(item);
        Next = item;
        Resume();
    }

    /// <summary>Moves an item that is not done to another place, below those that were pasted at the beginning. Put right before the next
    /// one it is next itself, and when the next one moves down, what comes up in its place is.</summary>
    public void Move(PasteItem item, int to, long now)
    {
        var from = _items.IndexOf(item);
        if (from < 0 || item.IsDone) return;
        _lastUsed = now;
        _items.RemoveAt(from);
        to = Math.Clamp(to, _items.TakeWhile(i => i.IsDone).Count(), _items.Count);
        var next = _items.IndexOf(Next!);
        _items.Insert(to, item);
        if (to == from) return;
        if (item != Next)
        {
            if (to == next) SetNext(item);
        }
        else if (to > from) SetNext(FirstFrom(from));
    }

    /// <summary>Takes an item that is not done out of the list.</summary>
    public void Remove(PasteItem item, long now)
    {
        var at = _items.IndexOf(item);
        if (at < 0 || item.IsDone) return;
        _lastUsed = now;
        _items.RemoveAt(at);
        if (item == Next) SetNext(FirstFrom(at));
    }

    /// <summary>Takes out what must not be kept any longer, whether it is done or not. True: there was something.</summary>
    public bool RemoveAll(Func<PasteItem, bool> isOver)
    {
        var over = _items.Where(isOver).ToList();
        foreach (var item in over)
        {
            var at = _items.IndexOf(item);
            _items.RemoveAt(at);
            _done.Remove(item);
            if (item == Next) SetNext(FirstFrom(at));
        }
        return over.Count > 0;
    }

    /// <summary>Unlike a jump, this leaves alone what stays on the clipboard for now.</summary>
    void SetNext(PasteItem? item)
    {
        if (item == Next) return;
        Next = item;
        _wanted = IsPaused ? null : item;
    }
}

/// <summary>A key or a mouse button when the app looks at it.</summary>
/// <param name="Down">It is down now.</param>
/// <param name="Pressed">It went down since the last look, even if it is up again.</param>
public readonly record struct KeyLook(bool Down, bool Pressed);

/// <summary>Tells a paste from an app that only looks at the clipboard (DESIGN.md §9.1): whether the paste keys or the mouse button went
/// down after the item was put there, and just now. After a paste it sees the next one coming. Nothing listens to the keyboard: the app
/// looks at these four keys many times a second.</summary>
public sealed class PasteGesture
{
    const long KeysMs = 500, ButtonMs = 1000;
    /// <summary>A browser that has only just been started asks this long after the keys. Then it has to be certain that they were the last thing the user did.</summary>
    const long LateMs = 1500;
    /// <summary>The clock of the last input goes in steps.</summary>
    const long InputMs = 30;
    /// <summary>Most people let go of Ctrl right after V. Whoever holds it for this long is about to press V again.</summary>
    const long HeldMs = 60;

    struct Press()
    {
        bool _down;
        long _since = long.MinValue / 2, _seen = long.MinValue / 2;

        public void Look(KeyLook key, long now)
        {
            if (key.Pressed || (key.Down && !_down)) _since = now;
            if (key.Pressed || key.Down) _seen = now;
            _down = key.Down;
        }

        public readonly bool After(long from, long now, long limit) => _since > from && now - _seen <= limit;
        public readonly long Since => _since;
    }

    Press _keys = new(), _button = new(), _click = new();
    /// <summary>What the user did last where the keys are hidden.</summary>
    Press _any = new();
    /// <summary>Whether Ctrl and Shift were down at the last look.</summary>
    bool _hadCtrl, _hadShift;
    /// <summary>The last paste was Shift+Insert.</summary>
    bool _byInsert;
    /// <summary>Since when Ctrl has been down without V, and whether it has been down all the time since V.</summary>
    long? _aloneSince;
    bool _isHeld;
    /// <summary>One of the paste keys has been down since they were pressed, and the last time that was so.</summary>
    bool _isDown;
    long _downAt = long.MinValue / 2;

    /// <summary>When the paste keys and the button went down last.</summary>
    public long KeysAt => _keys.Since;
    public long ButtonAt => _button.Since;

    /// <summary>The app in front has more rights than Nearclip, as an administrator for example. Windows hides from Nearclip which keys and buttons go down
    /// there, and only says when the user did something last (<see cref="Acted"/>).</summary>
    public bool IsHidden { get; set; }

    /// <summary>The app in front shows web pages. It asks in one process and pastes in another, which reads the item again. Others are through once they have asked.</summary>
    public bool IsBrowser { get; set; }

    /// <summary>The app in front has only just been started.</summary>
    public bool IsNew { get; set; }

    /// <summary>When the user did something last: pressed a key or let go of it, clicked or moved the mouse. Windows does not say what it was.</summary>
    public long InputAt { get; set; } = long.MinValue / 2;

    /// <param name="button">A mouse button where a click can paste.</param>
    /// <param name="click">Any mouse button, wherever the pointer is.</param>
    public void Look(KeyLook ctrl, KeyLook v, KeyLook shift, KeyLook insert, KeyLook button, KeyLook click, long now)
    {
        var (withV, withInsert) = (Both(ctrl, _hadCtrl, v), Both(shift, _hadShift, insert));
        (_hadCtrl, _hadShift) = (ctrl.Down, shift.Down);
        _keys.Look(new(withV.Down || withInsert.Down, withV.Pressed || withInsert.Pressed), now);
        _button.Look(button, now);
        _click.Look(click, now);
        if (withV.Down || withV.Pressed) _byInsert = false;
        else if (withInsert.Down || withInsert.Pressed) _byInsert = true;
        var (modifier, key) = _byInsert ? (shift, insert) : (ctrl, v);
        if (!modifier.Down) (_isHeld, _aloneSince) = (false, null);
        else if (key.Down || key.Pressed) (_isHeld, _aloneSince) = (true, key.Down ? null : now);
        else _aloneSince ??= now;
        if (withV.Pressed || withV.Down || withInsert.Pressed || withInsert.Down) _isDown = true;
        // Until this look, when they are up now.
        if (_isDown) _downAt = now;
        if (!ctrl.Down && !v.Down && !shift.Down && !insert.Down) _isDown = false;

        // When the app is held up between two looks, both keys can be up again. Ctrl that was down before was down with V then.
        static KeyLook Both(KeyLook modifier, bool had, KeyLook key) => new(modifier.Down && key.Down, key.Pressed && (modifier.Down || modifier.Pressed || had));
    }

    /// <summary>Somebody asks for the item where the keys are hidden, and the user did something last <paramref name="at"/> this time, whatever it was.</summary>
    /// <param name="inFront">It is the app in front that asks. Then that counts like a click that pastes. Not every app says who it is.</param>
    public void Acted(long at, bool inFront)
    {
        KeyLook tapped = new(Down: false, Pressed: true);
        _any.Look(tapped, at);
        if (inFront) _button.Look(tapped, at);
    }

    /// <summary>Whether what an app asks for now is pasted. Keys from before <paramref name="keysFrom"/> and a click from before
    /// <paramref name="put"/> took the item before this one.</summary>
    public bool IsPaste(long keysFrom, long put, long now) => _keys.After(keysFrom, now, KeysMs) || _button.After(put, now, ButtonMs);

    /// <summary>Whether an app may be late with a paste: the keys went down after the item was put there, and the user has done nothing since.</summary>
    public bool IsLatePaste(long put, long now) => _keys.After(put, now, LateMs) && InputAt <= _downAt + InputMs;

    /// <summary>Whether that may be pasted, and only the user can tell.</summary>
    public bool MayBePaste(long put, long now) => IsHidden && _any.After(put, now, ButtonMs);

    /// <summary>Whether the user is about to paste again: Ctrl is down again a moment before V, or still down although V is up, or there was
    /// a click, which may open the menu with Paste. Or the keys were down already. Where they are hidden the next paste can come at any time.</summary>
    /// <param name="since">When the last paste was.</param>
    /// <param name="isSlow">The browser is slow with that. Ctrl can still be down because the text is not there yet.</param>
    public bool IsComing(long since, long now, bool isSlow = false) =>
        IsHidden || KeysAt > since || _click.Since > since || (_aloneSince is { } alone && (!_isHeld || (!isSlow && now - alone >= HeldMs)));
}
