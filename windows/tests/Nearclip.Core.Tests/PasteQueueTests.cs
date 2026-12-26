using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>The list for pasting in order (DESIGN.md §9.1).</summary>
public sealed class PasteQueueTests
{
    sealed class Item(string key, long size = 0) : PasteItem(key)
    {
        public override long Size => size;
    }

    /// <summary>The list with a clock and a clipboard that does what the app does.</summary>
    sealed class Desk
    {
        public long Now = 10_000;
        public PasteQueue Queue { get; }
        public PasteGesture Gesture { get; } = new();
        /// <summary>What was put on the clipboard, in order.</summary>
        public List<string> Puts { get; } = [];

        public Desk(params string[] items)
        {
            Queue = new PasteQueue(Now);
            foreach (var item in items) Copy(item);
        }

        public string Rows => string.Join(' ', Queue.Items.Select(i => (i == Queue.Next ? ">" : "") + i.Key + (i.IsDone ? "+" : "")));
        public PasteItem this[string key] => Queue.Items.Last(i => i.Key == key);

        public Desk Update()
        {
            if (Queue.Wanted is not { } item) return this;
            Puts.Add(item.Key);
            Queue.Put(++Now);
            Assert.Null(Queue.Wanted);
            return this;
        }

        public Desk After(long ms)
        {
            Now += ms;
            return this;
        }

        /// <summary>The paste keys or the mouse button went down, and are up again when the app looks.</summary>
        public Desk Press() => Look(keys: new(Down: false, Pressed: true));
        public Desk Click() => Look(button: new(Down: false, Pressed: true));

        Desk Look(KeyLook keys = default, KeyLook button = default)
        {
            Gesture.Look(keys, keys, default, default, button, button, Now);
            return this;
        }

        public bool Copy(string key, long size = 0, long after = 3000)
        {
            Now += after;
            var added = Queue.Add(new Item(key, size), Now);
            Update();
            return added;
        }

        /// <summary>An app asks for the item, <paramref name="after"/> ms after it was put there, and is through with it some time later.</summary>
        public Desk Ask(bool pasted, long after = 3000)
        {
            Now += after;
            if (pasted) Press();
            Queue.Asked(Gesture, all: true, Now);
            return Through();
        }

        public Desk Paste() => Ask(pasted: true);

        public Desk Through()
        {
            while (Queue.IsBusy && !Queue.IsThrough(Gesture, Now)) Now += 10;
            Queue.Settle();
            return Update();
        }

        public Desk Do(Action<PasteQueue, long> action)
        {
            action(Queue, ++Now);
            return Update();
        }
    }

    [Fact]
    public void Starts_Empty_AndLeavesTheClipboardAlone()
    {
        var desk = new Desk();
        Assert.Equal(PasteQueueState.Empty, desk.Queue.State);
        Assert.Null(desk.Queue.Next);
        desk.Paste().Do((q, now) => q.Skip(now)).Do((q, now) => q.StepBack(now)).Do((q, now) => q.Continue(now));
        Assert.Equal(PasteQueueState.Empty, desk.Queue.State);
        Assert.Empty(desk.Puts);
    }

    [Fact]
    public void EveryPaste_TakesTheNextItem()
    {
        var desk = new Desk("a", "b", "c");
        Assert.Equal(">a b c", desk.Rows);
        // Each copy replaced the first item on the clipboard, which came back.
        Assert.Equal(["a", "a", "a"], desk.Puts);
        desk.Paste();
        Assert.Equal(("a+ >b c", 1), (desk.Rows, desk.Queue.DoneCount));
        desk.Paste();
        Assert.Equal(PasteQueueState.Ready, desk.Queue.State);
        desk.Paste();
        Assert.Equal("a+ b+ c+", desk.Rows);
        Assert.Equal(PasteQueueState.Done, desk.Queue.State);
        Assert.Equal(["a", "a", "a", "b", "c"], desk.Puts);
    }

    [Fact]
    public void CopyingAndPasting_CanBeMixed()
    {
        var desk = new Desk("a", "b");
        desk.Paste();
        desk.Copy("c");
        Assert.Equal("a+ >b c", desk.Rows);
        Assert.Equal("b", desk.Puts[^1]);
        desk.Paste().Paste();
        Assert.Equal(PasteQueueState.Done, desk.Queue.State);
        // The card is still there for a moment: a copy goes on with the list.
        desk.Copy("d");
        Assert.Equal("a+ b+ c+ >d", desk.Rows);
        Assert.Equal(PasteQueueState.Ready, desk.Queue.State);
    }

    [Fact]
    public void APaste_CountsAtOnce_ButTheItemStaysUntilTheAppIsThrough()
    {
        var desk = new Desk("a", "b").After(500).Press();
        var queue = desk.Queue;
        Assert.True(queue.Asked(desk.Gesture, all: false, desk.After(20).Now));
        Assert.Equal(("a+ >b", "a"), (desk.Rows, desk.Update().Puts[^1]));
        // Long after the keys the other formats still belong to that paste. The time starts anew with each of them.
        Assert.False(queue.Asked(desk.Gesture, all: true, desk.After(450).Now));
        Assert.False(queue.IsThrough(desk.Gesture, desk.After(499).Now));
        Assert.True(queue.IsThrough(desk.Gesture, desk.After(1).Now));
        queue.Settle();
        // Settling twice does not take another one.
        queue.Settle();
        Assert.Equal(("a+ >b", "b"), (desk.Rows, desk.Update().Puts[^1]));
        Assert.False(queue.IsThrough(desk.Gesture, desk.After(5000).Now));

        // An app that only looks is through much sooner.
        queue.Asked(desk.Gesture, all: false, desk.Now);
        Assert.Equal((false, true), (queue.IsThrough(desk.Gesture, desk.After(199).Now), queue.IsThrough(desk.Gesture, desk.After(1).Now)));
        queue.Asked(desk.Gesture, all: true, desk.Now);
        Assert.Equal((false, true), (queue.IsThrough(desk.Gesture, desk.After(79).Now), queue.IsThrough(desk.Gesture, desk.After(1).Now)));

        // A browser that was slow to ask is slow with the page, too. So is one that has only just been started, however quickly it asks, and also with the mouse. Other apps have what
        // they want once they have asked.
        foreach (var (isBrowser, isNew, isClick, asks, stays) in new[]
        {
            (true, false, false, 101, 1500), (true, false, false, 100, 500), (true, true, false, 10, 1500), (true, true, true, 10, 1500), (false, true, false, 101, 500),
        })
        {
            desk = new Desk("a", "b").After(500);
            (desk.Gesture.IsBrowser, desk.Gesture.IsNew) = (isBrowser, isNew);
            Assert.True(desk.Queue.Asked((isClick ? desk.Click() : desk.Press()).Gesture, all: true, desk.After(asks).Now));
            Assert.Equal((false, true), (desk.Queue.IsThrough(desk.Gesture, desk.After(stays - 1).Now), desk.Queue.IsThrough(desk.Gesture, desk.After(1).Now)));
        }

        // The last item stays just as long. The clipboard does not get back what it held before that.
        desk = new Desk("a").After(500).Press();
        Assert.True(desk.Queue.Asked(desk.Gesture, all: true, desk.Now));
        Assert.Equal((PasteQueueState.Done, true), (desk.Queue.State, desk.Queue.IsBusy));
        Assert.Equal((PasteQueueState.Done, false), (desk.Through().Queue.State, desk.Queue.IsBusy));
    }

    /// <summary>What an app gets that reads the clipboard <paramref name="first"/> ms after each of its pastes and again <paramref name="later"/>
    /// ms after that, as browsers do. Keys and clicks have their times in ms: C is Ctrl, S is Shift, I is Insert and M the mouse button.
    /// Nearclip looks at them every 10 to 16 ms, and which ms that is must not matter.</summary>
    static string Reads((int At, char Key, bool Down)[] input, int[] pastes, int first, int later)
    {
        var results = new HashSet<string>();
        foreach (var every in new[] { 10, 16 })
            for (var offset = 0; offset < every; offset++)
            {
                var desk = new Desk("1", "2", "3", "4");
                desk.Gesture.IsBrowser = true;
                var (start, asked) = (desk.Now, 0);
                HashSet<char> down = [], pressed = [];
                var got = pastes.Select(_ => "").ToArray();
                void Look()
                {
                    KeyLook Key(char key) => new(down.Contains(key), pressed.Remove(key));
                    var button = Key('M');
                    desk.Gesture.Look(Key('C'), Key('V'), Key('S'), Key('I'), button, button, desk.Now);
                }
                for (var ms = 0; ms <= pastes[^1] + first + later; ms++)
                {
                    desk.Now = start + ms;
                    foreach (var (_, key, isDown) in input.Where(i => i.At == ms))
                        if (!isDown) down.Remove(key);
                        else if (down.Add(key)) pressed.Add(key);
                    if (ms % every == offset)
                    {
                        Look();
                        if (desk.Queue.IsThrough(desk.Gesture, desk.Now)) desk.Queue.Settle();
                        desk.Update();
                    }
                    for (var i = 0; i < pastes.Length; i++)
                    {
                        if (ms != pastes[i] + first && ms != pastes[i] + first + later) continue;
                        got[i] += desk.Puts[^1];
                        // Windows asks only once for what is there.
                        if (asked == desk.Puts.Count) continue;
                        asked = desk.Puts.Count;
                        Look();
                        desk.Queue.Asked(desk.Gesture, all: true, desk.Now);
                    }
                }
                results.Add(string.Join(' ', got));
            }
        return Assert.Single(results);
    }

    /// <summary>The modifier goes down this long before the key, and both are let go like people do.</summary>
    static (int, char, bool)[] Chord(int at, int lead, char modifier = 'C', char key = 'V', int release = 110) =>
        [(at - lead, modifier, true), (at, key, true), (at + 80, key, false), (at + release, modifier, false)];

    static (int, char, bool)[] Tap(int at, char key) => [(at, key, true), (at + 60, key, false)];

    [Fact]
    public void EveryPaste_GetsItsItem_AlsoWhenTheAppReadsTwice()
    {
        // A form with quick keys: after Tab V comes only 30 ms after Ctrl, and the app has it 3 ms later.
        Assert.Equal("11 22 33", Reads([.. Chord(1000, 60), .. Chord(1330, 30), .. Chord(1660, 30)], [1000, 1330, 1660], first: 3, later: 10));
        Assert.Equal("11 22 33", Reads([.. Chord(1000, 60, 'S', 'I'), .. Chord(1330, 30, 'S', 'I'), .. Chord(1660, 30, 'S', 'I')], [1000, 1330, 1660], first: 3, later: 10));
        // V V V with Ctrl held down.
        (int, char, bool)[] held = [(900, 'C', true), .. new[] { 1000, 1170, 1340 }.SelectMany(at => new[] { (at, 'V', true), (at + 80, 'V', false) }), (1450, 'C', false)];
        Assert.Equal("11 22 33", Reads(held, [1000, 1170, 1340], first: 3, later: 10));
        Assert.Equal("11 22 33", Reads(held, [1000, 1170, 1340], first: 20, later: 30));
        // Edit > Paste with the mouse, twice in a row.
        Assert.Equal("11 22", Reads([.. Tap(1000, 'M'), .. Tap(1300, 'M'), .. Tap(1600, 'M'), .. Tap(1900, 'M')], [1300, 1900], first: 100, later: 40));
        // The first paste in a browser that has just started, on a slow PC: Ctrl is up when it asks, and the page follows 0.3 s later.
        Assert.Equal("11 22 33", Reads([.. Chord(1000, 60), .. Chord(1700, 60), .. Chord(2400, 60)], [1000, 1700, 2400], first: 260, later: 300));
        // Slower still: 0.6 s. Nobody goes on with Ctrl before the text is there, but some have not let go of it yet.
        foreach (var release in new[] { 110, 700 })
            Assert.Equal("11 22 33", Reads([.. new[] { 1000, 2100, 3200 }.SelectMany(at => Chord(at, 60, release: release))], [1000, 2100, 3200], first: 205, later: 600));
        // After Ctrl+V a capital letter does not need the next item.
        Assert.Equal("11 22", Reads([.. Chord(1000, 60), .. Tap(1250, 'S'), .. Chord(1700, 60)], [1000, 1700], first: 100, later: 300));
    }

    [Fact]
    public void ThePasteKeys_CountOnce_AlsoWhenTheyMadeRoomForTheItem()
    {
        var desk = new Desk("a", "b", "c").After(500).Press();
        desk.Queue.Asked(desk.Gesture, all: true, desk.After(60).Now);
        // Pressed again before the next item is there: it takes its place, and that very press pastes it.
        desk.After(90).Press().Through();
        Assert.Equal(("a+ >b c", "b"), (desk.Rows, desk.Puts[^1]));
        Assert.True(desk.Queue.Asked(desk.Gesture, all: true, desk.After(60).Now));
        Assert.Equal(("a+ b+ >c", "c"), (desk.Through().Rows, desk.Puts[^1]));
        Assert.Equal("a+ b+ >c", desk.Ask(pasted: false, after: 20).Rows);

        // A picture can take longer to get there. What was pressed before that pasted the item before once more.
        desk = new Desk("a", "b").After(500).Press();
        desk.Queue.Asked(desk.Gesture, all: true, desk.Now);
        desk.After(300).Press().Queue.Settle();
        Assert.Equal("a+ >b", desk.After(350).Update().Ask(pasted: false, after: 20).Rows);
    }

    [Fact]
    public void OnTheCard_RightAfterAPaste_TheClipboardFollowsWhenTheAppIsThrough()
    {
        foreach (var (action, rows, next) in new (Action<PasteQueue, long>, string, string)[]
        {
            ((q, now) => q.StepBack(now), ">a b c", "a"),
            ((q, now) => q.Skip(now), "a+ b+ >c", "c"),
            ((q, now) => q.Jump(q.Items[2], now), "a+ b >c", "c"),
            ((q, now) => q.Move(q.Items[2], 0, now), "a+ >c b", "c"),
            ((q, now) => q.Remove(q.Items[1], now), "a+ >c", "c"),
            ((q, now) => q.AddNext(new Item("pinned"), now), "a+ >pinned b c", "pinned"),
        })
        {
            var desk = new Desk("a", "b", "c").After(500).Press();
            desk.Queue.Asked(desk.Gesture, all: true, desk.Now);
            var puts = desk.Puts.Count;
            Assert.Equal((rows, puts), (desk.Do(action).Rows, desk.Puts.Count));
            Assert.Equal((rows, puts + 1, next), (desk.Through().Rows, desk.Puts.Count, desk.Puts[^1]));
        }
    }

    [Fact]
    public void TheSameTextTwice_IsTwoItems_UnlessItIsOneCopy()
    {
        var desk = new Desk("a", "b");
        Assert.True(desk.Copy("a"));
        Assert.Equal(">a b a", desk.Rows);
        // Ctrl+C pressed twice, or a screenshot tool that sets its picture twice.
        var puts = desk.Puts.Count;
        Assert.True(desk.Copy("a"));
        Assert.Equal(">a b a", desk.Rows);
        // Nearclip's item is back all the same.
        Assert.Equal(puts + 1, desk.Puts.Count);
        // Once it is pasted, the same text again is for another place.
        desk.Paste().Paste().Paste();
        desk.Copy("a", after: 100);
        Assert.Equal("a+ b+ a+ >a", desk.Rows);
    }

    [Fact]
    public void ThePiecesOfAText_AreAllThere_AsManyAsFit()
    {
        static IEnumerable<Item> Pieces(params string[] keys) => keys.Select(key => new Item(key));
        var desk = new Desk("a");
        desk.Do((q, now) => q.LeaveOut(files: false, now));
        // Two cells next to each other can have the same number. The list goes on, also when something else was on the clipboard.
        desk.Do((q, now) => Assert.Equal(3, q.AddPieces(Pieces("0", "0", "1"), now)));
        Assert.Equal((">a 0 0 1", PasteQueueState.Ready, "a"), (desk.Rows, desk.Queue.State, desk.Puts[^1]));
        desk.Paste().Paste().Paste();
        Assert.Equal(("a+ 0+ 0+ >1", "1"), (desk.Rows, desk.Puts[^1]));
        // Of a long text those from its beginning. What is done makes room for them.
        var lines = Enumerable.Range(1, 60).Select(i => "line " + i).ToArray();
        desk.Do((q, now) => Assert.Equal(PasteQueue.MaxItems - 1, q.AddPieces(Pieces(lines), now)));
        Assert.Equal((PasteQueue.MaxItems, 0, "line 49"), (desk.Queue.Items.Count, desk.Queue.DoneCount, desk.Queue.Items[^1].Key));
        desk.Do((q, now) => Assert.Equal(0, q.AddPieces(Pieces("too many"), now)));
        Assert.Equal(("1", PasteQueueState.Ready), (desk.Queue.Next!.Key, desk.Queue.State));
        // A list that is through goes on with them.
        desk = new Desk("a").Paste();
        desk.Do((q, now) => q.AddPieces(Pieces("b", "c"), now));
        Assert.Equal(("a+ >b c", "b"), (desk.Rows, desk.Puts[^1]));
    }

    [Fact]
    public void SkipAndStepBack()
    {
        var desk = new Desk("a", "b", "c").Do((q, now) => q.Skip(now));
        Assert.Equal(("a+ >b c", "b"), (desk.Rows, desk.Puts[^1]));
        desk.Paste();
        Assert.True(desk.Queue.CanStepBack);
        desk.Do((q, now) => q.StepBack(now));
        Assert.Equal(("a+ >b c", "b"), (desk.Rows, desk.Puts[^1]));
        desk.Do((q, now) => q.StepBack(now));
        Assert.Equal((">a b c", "a"), (desk.Rows, desk.Puts[^1]));
        Assert.False(desk.Queue.CanStepBack);
        desk.Do((q, now) => q.StepBack(now));
        Assert.Equal(">a b c", desk.Rows);
        desk.Do((q, now) => q.Skip(now)).Do((q, now) => q.Skip(now)).Do((q, now) => q.Skip(now)).Do((q, now) => q.Skip(now));
        Assert.Equal(PasteQueueState.Done, desk.Queue.State);
    }

    [Fact]
    public void AJump_LeavesNothingBehind()
    {
        var desk = new Desk("a", "b", "c", "d").Paste().Do((q, now) => q.Jump(q.Items[3], now));
        Assert.Equal(("a+ b c >d", "d"), (desk.Rows, desk.Puts[^1]));
        desk.Paste();
        Assert.Equal("a+ >b c d+", desk.Rows);
        // Step back goes to what was pasted last, wherever it stands.
        desk.Do((q, now) => q.StepBack(now));
        Assert.Equal("a+ b c >d", desk.Rows);
        // An item that is done can be pasted again.
        desk.Do((q, now) => q.Jump(q.Items[0], now));
        Assert.Equal((">a b c d", 0), (desk.Rows, desk.Queue.DoneCount));
        var puts = desk.Puts.Count;
        desk.Do((q, now) => q.Jump(q.Items[0], now)).Do((q, now) => q.Jump(new Item("elsewhere"), now));
        Assert.Equal(puts, desk.Puts.Count);
    }

    [Theory]
    [InlineData("d", 1, "a+ >d b c")] // right before the next one: next itself
    [InlineData("d", 0, "a+ >d b c")] // what was pasted at the beginning stays on top
    [InlineData("d", 2, "a+ >b d c")]
    [InlineData("b", 2, "a+ >c b d")] // the next one moves down: what comes up is next
    [InlineData("b", 9, "a+ >c d b")]
    [InlineData("b", 0, "a+ >b c d")]
    [InlineData("c", 2, "a+ >b c d")]
    [InlineData("c", -5, "a+ >c b d")]
    [InlineData("a", 3, "a+ >b c d")] // done
    public void Moving_KeepsTheOrderOneSees(string item, int to, string rows)
    {
        var desk = new Desk("a", "b", "c", "d").Paste();
        desk.Do((q, now) => q.Move(desk[item], to, now));
        Assert.Equal(rows, desk.Rows);
        Assert.Equal(desk.Queue.Next!.Key, desk.Puts[^1]);
    }

    [Fact]
    public void Moving_WithItemsLeftBehind()
    {
        var desk = new Desk("a", "b", "c", "d").Do((q, now) => q.Jump(q.Items[2], now)).Do((q, now) => q.Move(q.Items[0], 3, now));
        Assert.Equal("b >c d a", desk.Rows);
        desk.Do((q, now) => q.Move(q.Items[1], 2, now));
        Assert.Equal("b >d c a", desk.Rows);
        desk.Paste().Paste().Paste();
        Assert.Equal(">b d+ c+ a+", desk.Rows);

        // Among the items left behind it is not next, only right before the next one.
        desk = new Desk("a", "b", "c", "d").Do((q, now) => q.Jump(q.Items[2], now)).Do((q, now) => q.Move(q.Items[3], 0, now));
        Assert.Equal("d a b >c", desk.Rows);
        desk.Do((q, now) => q.Move(q.Items[0], 2, now));
        Assert.Equal(("a b >d c", "d"), (desk.Rows, desk.Puts[^1]));
    }

    [Fact]
    public void Removing()
    {
        var desk = new Desk("a", "b", "c", "d").Paste();
        desk.Do((q, now) => q.Remove(desk["c"], now)).Do((q, now) => q.Remove(desk["a"], now));
        Assert.Equal(("a+ >b d", "b"), (desk.Rows, desk.Puts[^1]));
        desk.Do((q, now) => q.Remove(desk["b"], now));
        Assert.Equal(("a+ >d", "d"), (desk.Rows, desk.Puts[^1]));
        desk.Do((q, now) => q.Remove(desk["d"], now));
        Assert.Equal((PasteQueueState.Done, "a+"), (desk.Queue.State, desk.Rows));

        desk = new Desk("a").Do((q, now) => q.Remove(q.Items[0], now));
        Assert.Equal(PasteQueueState.Empty, desk.Queue.State);
        Assert.Null(desk.Queue.Wanted);
    }

    [Fact]
    public void WhatMustNotBeKept_GoesWhetherItIsDoneOrNot()
    {
        var desk = new Desk("card", "a", "card 2", "b").Paste().Paste();
        Assert.False(desk.Queue.RemoveAll(i => i.Key == "x"));
        Assert.True(desk.Queue.RemoveAll(i => i.Key.StartsWith("card")));
        desk.Update();
        Assert.Equal(("a+ >b", "b", 1), (desk.Rows, desk.Puts[^1], desk.Queue.DoneCount));
        desk.Do((q, now) => q.StepBack(now));
        Assert.Equal(">a b", desk.Rows);
        desk.Queue.RemoveAll(_ => true);
        Assert.Equal((PasteQueueState.Empty, false), (desk.Queue.State, desk.Queue.CanStepBack));
    }

    [Fact]
    public void WhatIsNotAdded_StaysOnTheClipboard()
    {
        var desk = new Desk("a", "b");
        var puts = desk.Puts.Count;
        desk.Do((q, now) => q.LeaveOut(files: true, now));
        Assert.Equal((PasteQueueState.Paused, true, puts), (desk.Queue.State, desk.Queue.LeftOutFiles, desk.Puts.Count));
        // Pasting the files is not the list's business.
        desk.Paste();
        Assert.Equal((PasteQueueState.Paused, ">a b"), (desk.Queue.State, desk.Rows));
        desk.Do((q, now) => q.Continue(now));
        Assert.Equal((PasteQueueState.Ready, false, "a", puts + 1), (desk.Queue.State, desk.Queue.LeftOutFiles, desk.Puts[^1], desk.Puts.Count));

        // A copy that can be added goes on, too.
        desk.Do((q, now) => q.LeaveOut(files: false, now));
        desk.Copy("c");
        Assert.Equal((PasteQueueState.Ready, ">a b c", "a"), (desk.Queue.State, desk.Rows, desk.Puts[^1]));
        // So do the buttons and a click on a row.
        foreach (var action in new Action<PasteQueue, long>[] { (q, now) => q.Skip(now), (q, now) => q.StepBack(now), (q, now) => q.Jump(q.Next!, now) })
        {
            desk.Do((q, now) => q.LeaveOut(files: false, now));
            puts = desk.Puts.Count;
            desk.Do(action);
            Assert.Equal((PasteQueueState.Ready, puts + 1), (desk.Queue.State, desk.Puts.Count));
        }
        // Tidying up the list does not.
        desk.Do((q, now) => q.LeaveOut(files: false, now));
        puts = desk.Puts.Count;
        desk.Do((q, now) => q.Move(q.Items[2], 0, now)).Do((q, now) => q.Remove(q.Items[0], now));
        Assert.Equal((PasteQueueState.Paused, ">a b", puts), (desk.Queue.State, desk.Rows, desk.Puts.Count));
    }

    [Fact]
    public void WhatIsNotAdded_StaysAlso_WhenTheListIsOver()
    {
        var desk = new Desk("a").Do((q, now) => q.LeaveOut(files: false, now)).Do((q, now) => q.Skip(now));
        Assert.Equal((PasteQueueState.Done, true), (desk.Queue.State, desk.Queue.IsPaused));
        desk = new Desk("a").Do((q, now) => q.LeaveOut(files: false, now)).Do((q, now) => q.Remove(q.Items[0], now));
        Assert.Equal((PasteQueueState.Empty, true), (desk.Queue.State, desk.Queue.IsPaused));
        // Nothing to go on with: only the hint that files cannot be added.
        desk = new Desk().Do((q, now) => q.LeaveOut(files: true, now));
        Assert.Equal((PasteQueueState.Empty, false, true), (desk.Queue.State, desk.Queue.IsPaused, desk.Queue.LeftOutFiles));
        desk.Copy("a");
        Assert.Equal((PasteQueueState.Ready, false), (desk.Queue.State, desk.Queue.LeftOutFiles));
    }

    [Fact]
    public void SensitiveText_ThatWasTakenOff_WaitsForTheUser()
    {
        const long nine = 9 * 60_000, two = 2 * 60_000;
        var desk = new Desk("card", "b");
        var puts = desk.Puts.Count;
        desk.Do((q, _) => q.Withdrawn());
        // An app that asks now gets nothing of the list.
        desk.Paste();
        Assert.Equal((PasteQueueState.Paused, false, ">card b", puts), (desk.Queue.State, desk.Queue.LeftOutFiles, desk.Rows, desk.Puts.Count));
        desk.Do((q, now) => q.Continue(now));
        Assert.Equal((PasteQueueState.Ready, "card", puts + 1), (desk.Queue.State, desk.Puts[^1], desk.Puts.Count));
        desk.Do((q, _) => q.Withdrawn()).Do((q, now) => q.Skip(now));
        Assert.Equal((PasteQueueState.Ready, "card+ >b", "b"), (desk.Queue.State, desk.Rows, desk.Puts[^1]));
        // Nobody did anything, so the ten minutes go on.
        desk.After(nine).Do((q, _) => q.Withdrawn());
        Assert.False(desk.Queue.IsIdle(desk.Now));
        Assert.True(desk.Queue.IsIdle(desk.After(two).Now));
    }

    [Fact]
    public void AnAppThatReadsEveryChange_IsNotAPaste()
    {
        var desk = new Desk("a", "b");
        var puts = desk.Puts.Count;
        desk.Ask(pasted: false, after: 90);
        Assert.Equal((">a b", false, puts + 1), (desk.Rows, desk.Queue.HasReader, desk.Puts.Count));
        // The second time in a row the item stays as it is.
        desk.Ask(pasted: false, after: 90);
        Assert.Equal((">a b", true, puts + 1), (desk.Rows, desk.Queue.HasReader, desk.Puts.Count));
        // Now a request says nothing any more, whatever was pressed.
        desk.Paste();
        Assert.Equal(">a b", desk.Rows);
        desk.Do((q, now) => q.Skip(now)).Ask(pasted: false, after: 90);
        Assert.Equal(("a+ >b", true, puts + 2), (desk.Rows, desk.Queue.HasReader, desk.Puts.Count));
        Assert.False(desk.Queue.Tick(desk.Gesture, desk.After(5000).Now));
    }

    [Fact]
    public void WithSuchAnApp_ThePasteKeysGoOn()
    {
        // Nor does a late request count then.
        var late = new Desk("a", "b").Ask(pasted: false, after: 90).Ask(pasted: false, after: 90);
        late.Press().Queue.Asked(late.Gesture, all: true, late.After(600).Now);
        Assert.Equal(">a b", late.Rows);
        var desk = new Desk("a", "b", "c", "d").Ask(pasted: false, after: 90).Ask(pasted: false, after: 90);
        var queue = desk.Queue;
        Assert.False(queue.Pressed(desk.Gesture, desk.Now));
        Assert.True(queue.Pressed(desk.After(1000).Press().Gesture, desk.Now));
        Assert.Equal(("a+ >b c d", "a"), (desk.Rows, desk.Update().Puts[^1]));
        // Whoever asks meanwhile pastes nothing, and does not cut the time short that the app in front has.
        Assert.False(queue.Asked(desk.Gesture, all: true, desk.After(100).Now));
        Assert.False(queue.Pressed(desk.Gesture, desk.Now));
        Assert.False(queue.IsThrough(desk.Gesture, desk.After(399).Now));
        Assert.True(queue.IsThrough(desk.Gesture, desk.After(1).Now));
        Assert.Equal(("a+ >b c d", "b"), (desk.Through().Rows, desk.Puts[^1]));
        // One press takes one item, although the other app reads the next one right after it.
        Assert.False(queue.Pressed(desk.Gesture, desk.Now));
        Assert.Equal("a+ >b c d", desk.Ask(pasted: false, after: 20).Rows);
        // A copy right after the keys finds the item pasted.
        Assert.True(queue.Pressed(desk.After(50).Press().Gesture, desk.Now));
        desk.Copy("e", after: 40);
        Assert.Equal(("a+ b+ >c d e", "c"), (desk.Rows, desk.Puts[^1]));
        // What is not in the list is pasted without it.
        desk.Do((q, now) => q.LeaveOut(files: false, now));
        Assert.False(queue.Pressed(desk.After(50).Press().Gesture, desk.Now));
    }

    [Fact]
    public void WithSuchAnApp_TheNextPasteHasToWaitALittleLonger()
    {
        var desk = new Desk("a", "b", "c").Ask(pasted: false, after: 90).Ask(pasted: false, after: 90);
        var queue = desk.Queue;
        queue.Pressed(desk.After(1000).Press().Gesture, desk.Now);
        // The app that reads everything asks late, which is no reason to wait. The paste keys again make room.
        queue.Asked(desk.Gesture, all: true, desk.After(200).Press().Now);
        Assert.False(queue.IsThrough(desk.Gesture, desk.After(99).Now));
        Assert.True(queue.IsThrough(desk.Gesture, desk.After(1).Now));
        // Nobody knows whether the app got this item then or the one before once more, and none may be lost.
        Assert.Equal(("a+ >b c", "b"), (desk.Through().Rows, desk.Puts[^1]));
        Assert.False(queue.Pressed(desk.Gesture, desk.Now));
    }

    [Fact]
    public void AClickThatMayHaveBeenAPaste_AsksForSkip()
    {
        var desk = new Desk("a", "b", "c", "d").Ask(pasted: false, after: 90).Ask(pasted: false, after: 90);
        var queue = desk.Queue;
        // Into the next field, and then the keys.
        Assert.False(queue.Pressed(desk.After(400).Click().Gesture, desk.Now));
        Assert.False(queue.Tick(desk.Gesture, desk.After(1400).Now));
        Assert.True(queue.Pressed(desk.Press().Gesture, desk.Now));
        Assert.False(queue.Tick(desk.Gesture, desk.After(200).Now));
        desk.Through().Ask(pasted: false, after: 30);
        Assert.Equal(("a+ >b c d", false), (desk.Rows, queue.NeedsSkip));
        // Nothing follows the click: it may have been "Paste" in a menu.
        queue.Pressed(desk.After(400).Click().Gesture, desk.Now);
        Assert.Equal((false, true, true), (queue.Tick(desk.Gesture, desk.After(1000).Now), queue.Tick(desk.Gesture, desk.After(500).Now), queue.NeedsSkip));
        Assert.False(queue.Tick(desk.Gesture, desk.Now));
        // The hint stays for the next one, until the keys are used or that app is gone.
        desk.Do((q, now) => q.Skip(now)).Ask(pasted: false, after: 30);
        Assert.Equal(("a+ b+ >c d", true), (desk.Rows, queue.NeedsSkip));
        Assert.Equal((true, false), (queue.Pressed(desk.After(300).Press().Gesture, desk.Now), queue.NeedsSkip));
        Assert.Equal("a+ b+ c+ >d", desk.Through().Rows);
        queue.Pressed(desk.After(100).Click().Gesture, desk.Now);
        Assert.Equal((true, true), (queue.Tick(desk.Gesture, desk.After(1600).Now), queue.NeedsSkip));
        Assert.Equal((true, false, false), (queue.Tick(desk.Gesture, desk.After(500).Now), queue.NeedsSkip, queue.HasReader));
    }

    [Fact]
    public void OnceThatAppIsGone_PastesAreNoticedAgain()
    {
        var desk = new Desk("a", "b", "c").Ask(pasted: false, after: 90).Ask(pasted: false, after: 90).Do((q, now) => q.Skip(now));
        Assert.False(desk.Queue.Tick(desk.Gesture, desk.After(1500).Now));
        Assert.True(desk.Queue.HasReader);
        Assert.True(desk.Queue.Tick(desk.Gesture, desk.After(1000).Now));
        Assert.False(desk.Queue.HasReader);
        Assert.False(desk.Queue.Tick(desk.Gesture, desk.Now));
        desk.Paste();
        Assert.Equal("a+ b+ >c", desk.Rows);
    }

    [Fact]
    public void LateOrSingleReads_DoNotCount()
    {
        var desk = new Desk("a", "b");
        for (var i = 0; i < 5; i++)
        {
            // Now and then somebody looks at the clipboard: the item is promised again each time.
            desk.Ask(pasted: false, after: 90).Ask(pasted: false, after: 2500);
            Assert.False(desk.Queue.HasReader);
        }
        // A paste in between starts the count over.
        desk.Ask(pasted: false, after: 90).Paste().Ask(pasted: false, after: 90);
        Assert.Equal(("a+ >b", false), (desk.Rows, desk.Queue.HasReader));
    }

    [Fact]
    public void WhereTheKeysAreHidden_ARequestFromThatApp_AfterAnyInput_IsAPaste()
    {
        var desk = new Desk("a", "b", "c");
        var (queue, gesture) = (desk.Queue, desk.Gesture);
        gesture.IsHidden = true;
        gesture.Acted(desk.After(3000).Now - 20, inFront: true);
        Assert.True(queue.Asked(gesture, all: true, desk.Now));
        Assert.Equal(("a+ >b c", false), (desk.Rows, queue.NeedsSkip));
        // Nothing will tell that the next paste is coming, so the next item does not wait for it.
        Assert.Equal((false, true), (queue.IsThrough(gesture, desk.After(119).Now), queue.IsThrough(gesture, desk.After(1).Now)));
        Assert.Equal("b", desk.Through().Puts[^1]);
        // Letting go of the keys was before that item was there. An app that looks at every change is no paste, also when it is the one in front.
        gesture.Acted(desk.Now - 20, inFront: true);
        Assert.False(queue.Asked(gesture, all: true, desk.After(30).Now));
        Assert.Equal(("a+ >b c", false), (desk.Through().Rows, queue.NeedsSkip));
        // Neither is a look long after the user did something.
        gesture.Acted(desk.After(10).Now, inFront: true);
        Assert.False(queue.Asked(gesture, all: true, desk.After(1001).Now));
        Assert.Equal(("a+ >b c", "b"), (desk.Through().Rows, desk.Puts[^1]));
    }

    [Fact]
    public void WhereTheKeysAreHidden_AndNobodyKnowsWhoAsks_TheUserHasToSkip()
    {
        var desk = new Desk("a", "b", "c", "d");
        var (queue, gesture) = (desk.Queue, desk.Gesture);
        gesture.IsHidden = true;
        gesture.Acted(desk.After(3000).Now - 20, inFront: false);
        Assert.True(queue.Asked(gesture, all: true, desk.Now));
        Assert.Equal((">a b c d", true), (desk.Through().Rows, queue.NeedsSkip));
        Assert.False(queue.Tick(gesture, desk.Now));
        // The hint stays for the next one, and goes with the first paste that can be told.
        desk.Do((q, now) => q.Skip(now));
        Assert.Equal(("a+ >b c d", true), (desk.Rows, queue.NeedsSkip));
        gesture.Acted(desk.After(3000).Now - 20, inFront: true);
        Assert.True(queue.Asked(gesture, all: true, desk.Now));
        Assert.Equal(("a+ b+ >c d", false), (desk.Through().Rows, queue.NeedsSkip));

        // An app that reads every change leaves nothing to go by.
        desk.Ask(pasted: false, after: 30).Ask(pasted: false, after: 30);
        Assert.Equal((true, false), (queue.HasReader, queue.NeedsSkip));
        Assert.Equal((true, true), (queue.Tick(gesture, desk.Now), queue.NeedsSkip));
        // In another app the keys tell again.
        gesture.IsHidden = false;
        Assert.Equal((true, false, false), (queue.Tick(gesture, desk.Now), queue.NeedsSkip, queue.Tick(gesture, desk.Now)));
        Assert.True(queue.Pressed(desk.After(500).Press().Gesture, desk.Now));
        Assert.Equal("a+ b+ c+ >d", desk.Through().Rows);
    }

    [Fact]
    public void AnAppThatPutsBackWhatItRead_DoesNotFillTheList()
    {
        var desk = new Desk("a", "b");
        for (var i = 0; i < 10; i++)
        {
            desk.Ask(pasted: false, after: 60);
            desk.Copy("a", after: 60);
        }
        Assert.Equal((">a b", true), (desk.Rows, desk.Queue.HasReader));
        // It ends: what the app wrote is the right thing and stays.
        var puts = desk.Puts.Count;
        desk.Copy("a", after: 60);
        Assert.Equal((puts, PasteQueueState.Ready), (desk.Puts.Count, desk.Queue.State));
        // An answer to an item that has been pasted meanwhile is no copy either.
        desk.Queue.Pressed(desk.After(10).Press().Gesture, desk.Now);
        desk.Copy("a", after: 60);
        Assert.Equal(("a+ >b", "b"), (desk.Rows, desk.Puts[^1]));
        desk.Queue.Pressed(desk.After(10).Press().Gesture, desk.Now);
        desk.Queue.Asked(desk.Gesture, all: true, desk.After(20).Now);
        desk.Copy("b", after: 60);
        Assert.Equal("a+ b+", desk.Rows);
    }

    [Fact]
    public void ACopyRightAfterAPaste_DoesNotUndoIt()
    {
        var desk = new Desk("a", "b");
        desk.Queue.Asked(desk.After(500).Press().Gesture, all: true, desk.Now);
        desk.Copy("c", after: 30);
        Assert.Equal(("a+ >b c", "b"), (desk.Rows, desk.Puts[^1]));
        Assert.Equal("a+ >b c", desk.After(60).Through().Rows);
        desk.Queue.Asked(desk.After(500).Press().Gesture, all: true, desk.Now);
        desk.Do((q, now) => q.LeaveOut(files: false, now));
        Assert.Equal(("a+ b+ >c", PasteQueueState.Paused), (desk.Rows, desk.Queue.State));
        // The app is not at anything of the list any more, so nothing takes the place of what is there now.
        Assert.Equal(("a+ b+ >c", "b"), (desk.After(600).Through().Rows, desk.Puts[^1]));
    }

    [Fact]
    public void AShortcut_PastesItsItemFirst()
    {
        var desk = new Desk("a", "b").Paste();
        desk.Do((q, now) => q.AddNext(new Item("pinned"), now));
        Assert.Equal(("a+ >pinned b", "pinned"), (desk.Rows, desk.Puts[^1]));
        desk.Paste();
        Assert.Equal(("a+ pinned+ >b", "b"), (desk.Rows, desk.Puts[^1]));
        desk = new Desk().Do((q, now) => q.AddNext(new Item("pinned"), now));
        Assert.Equal(">pinned", desk.Rows);
    }

    [Fact]
    public void TheListIsNotEndless()
    {
        var desk = new Desk();
        for (var i = 0; i < PasteQueue.MaxItems; i++) Assert.True(desk.Copy("i" + i));
        Assert.False(desk.Copy("too many"));
        Assert.Equal((PasteQueue.MaxItems, PasteQueueState.Paused), (desk.Queue.Items.Count, desk.Queue.State));
        Assert.False(desk.Queue.AddNext(new Item("x"), desk.Now));
        // What is done makes room.
        desk.Do((q, now) => q.Continue(now)).Paste().Paste();
        Assert.True(desk.Copy("new"));
        Assert.Equal((PasteQueue.MaxItems, 1, "i1"), (desk.Queue.Items.Count, desk.Queue.DoneCount, desk.Queue.Items[0].Key));
        Assert.True(desk.Copy("newer"));
        Assert.False(desk.Copy("newest"));

        const long large = PasteQueue.MaxBytes / 2;
        desk = new Desk();
        Assert.True(desk.Copy("a", large) && desk.Copy("b", large));
        Assert.False(desk.Copy("c", 1));
        desk.Do((q, now) => q.Continue(now)).Paste();
        Assert.True(desk.Copy("d", large));
        Assert.Equal(">b d", desk.Rows);
        Assert.False(desk.Copy("e", PasteQueue.MaxBytes + 1));
        Assert.Equal(">b d", desk.Rows);
    }

    [Fact]
    public void TenMinutesWithoutACopyAPasteOrAClick_EndIt()
    {
        const long nine = 9 * 60_000, two = 2 * 60_000;
        var desk = new Desk("a", "b", "c");
        Assert.False(desk.Queue.IsIdle(desk.After(nine).Now));
        desk.Paste();
        Assert.False(desk.Queue.IsIdle(desk.After(nine).Now));
        desk.Copy("d", after: 0);
        Assert.False(desk.Queue.IsIdle(desk.After(nine).Now));
        desk.Do((q, now) => q.Move(q.Items[3], 2, now));
        Assert.False(desk.Queue.IsIdle(desk.After(nine).Now));
        desk.Do((q, now) => q.LeaveOut(files: false, now));
        Assert.False(desk.Queue.IsIdle(desk.After(nine).Now));
        // An app that looks at the clipboard is nobody.
        desk.Ask(pasted: false, after: 0);
        Assert.True(desk.Queue.IsIdle(desk.After(two).Now));
    }

    [Fact]
    public void PasteKeys_CountWhileTheyAreDownAndAMomentLonger()
    {
        var gesture = new PasteGesture();
        void Look(long now, bool keys = false, bool pressed = false)
        {
            var both = new KeyLook(keys, pressed);
            gesture.Look(both, both, default, default, default, default, now);
        }
        bool IsPaste(long put, long now) => gesture.IsPaste(put, put, now);
        Look(0);
        Assert.False(IsPaste(0, 1));
        // Put on the clipboard at 1000, pasted at 1100.
        Look(1100, keys: true);
        Assert.True(IsPaste(1000, 1101));
        // The same press does not paste the item that follows, however long it lasts.
        Look(1300, keys: true);
        Assert.False(IsPaste(1180, 1301));
        Look(1310);
        Assert.True(IsPaste(1000, 1700));
        Assert.False(IsPaste(1000, 1801));
        // Pressed and let go between two looks.
        Look(2000, pressed: true);
        Assert.True(IsPaste(1900, 2001));
        Look(2016);
        Assert.True(IsPaste(1900, 2400));
        Assert.False(IsPaste(1900, 2517));
        // Held down, the keys repeat, and the app pastes each time.
        Look(3000, keys: true, pressed: true);
        Look(3300, keys: true, pressed: true);
        Assert.True(IsPaste(3100, 3301));
    }

    [Fact]
    public void OnlyCtrlWithV_AndShiftWithInsert_ArePasteKeys()
    {
        KeyLook up = default, down = new(true, true);
        var gesture = new PasteGesture();
        bool IsPaste(KeyLook ctrl, KeyLook v, KeyLook shift, KeyLook insert, long now)
        {
            gesture.Look(up, up, up, up, up, up, now - 900);
            gesture.Look(ctrl, v, shift, insert, up, up, now);
            return gesture.IsPaste(now - 1, now - 1, now);
        }
        Assert.True(IsPaste(down, down, up, up, 1000));
        Assert.True(IsPaste(up, up, down, down, 2000));
        Assert.True(IsPaste(down, down, down, up, 3000)); // as plain text
        Assert.False(IsPaste(down, up, up, up, 4000));
        Assert.False(IsPaste(up, down, down, up, 5000)); // a capital V
        Assert.False(IsPaste(down, up, up, down, 6000)); // that copies
        // Tapped between two looks.
        Assert.True(IsPaste(new(false, true), new(false, true), up, up, 7000));
    }

    /// <summary>The app was held up for a moment: it saw Ctrl or Shift go down, and then both keys were up again already.</summary>
    [Fact]
    public void KeysThatWereLetGoBetweenTwoLooks_ArePasteKeys()
    {
        KeyLook up = default, down = new(true, true), wasPressed = new(false, true);
        foreach (var isInsert in new[] { false, true })
        {
            var desk = new Desk("a", "b").After(1000);
            void Look(KeyLook modifier, KeyLook key) =>
                desk.Gesture.Look(isInsert ? up : modifier, isInsert ? up : key, isInsert ? modifier : up, isInsert ? key : up, up, up, desk.Now);
            Look(up, up);
            desk.After(10);
            Look(down, up);
            desk.After(120);
            Look(up, wasPressed);
            Assert.True(desk.Queue.Asked(desk.Gesture, all: true, desk.Now));
            Assert.Equal("a+ >b", desk.Rows);
            // V alone, long after Ctrl.
            desk.Through().After(1000);
            Look(up, up);
            desk.After(120);
            Look(up, wasPressed);
            Assert.False(desk.Queue.Asked(desk.Gesture, all: true, desk.Now));
            Assert.Equal("a+ >b", desk.Rows);
        }
    }

    /// <summary>A browser that has only just been started asked 563 ms after the keys.</summary>
    [Fact]
    public void ALateRequest_IsAPaste_WhenTheKeysWereTheLastThing()
    {
        KeyLook up = default, down = new(true, false);
        // The keys go down 1000 ms after the item was put there and are let go one after the other, and the app asks this long after that.
        (bool Pasted, string Rows) Late(long after, Action<Desk>? meanwhile = null, long lookEvery = 10)
        {
            var desk = new Desk("a", "b").After(1000);
            var pressed = desk.Now;
            void Look(KeyLook ctrl, KeyLook v, KeyLook click = default) => desk.Gesture.Look(ctrl, v, up, up, up, click, desk.Now);
            for (; desk.Now < pressed + 200; desk.Now += lookEvery)
            {
                var (ctrl, v) = (desk.Now < pressed + 150, desk.Now < pressed + 80);
                Look(ctrl ? down : up, v ? down : up);
                desk.Gesture.InputAt = v ? pressed : ctrl ? pressed + 80 : pressed + 150;
            }
            meanwhile?.Invoke(desk);
            desk.Now = pressed + 80 + after;
            Look(up, up);
            return (desk.Queue.Asked(desk.Gesture, all: true, desk.Now), desk.Rows);
        }
        foreach (var after in new[] { 450L, 563, 1400 }) Assert.Equal((true, "a+ >b"), Late(after));
        Assert.Equal((false, ">a b"), Late(1520));
        // Also when a busy PC looks at the keys only now and then.
        Assert.Equal((true, "a+ >b"), Late(700, lookEvery: 60));
        // Not when something else was pressed, clicked or moved in between, or when somebody has asked before.
        Assert.Equal((false, ">a b"), Late(700, desk => desk.Gesture.InputAt = desk.Now));
        Assert.Equal((false, ">a b"), Late(700, desk =>
        {
            desk.Now += 200;
            desk.Queue.Asked(new PasteGesture(), all: true, desk.Now);
        }));
        // Nor for keys from before the item was there. They took the one before it.
        Assert.Equal((false, ">a b"), Late(700, desk => desk.Do((q, now) => q.Continue(now))));
    }

    [Fact]
    public void TheNextPaste_IsSeenComing()
    {
        KeyLook up = default, down = new(true, false);
        PasteGesture gesture = new();
        void Look(long now, KeyLook ctrl = default, KeyLook v = default, KeyLook shift = default, KeyLook click = default) => gesture.Look(ctrl, v, shift, up, up, click, now);
        // Pasted at 1000. Most people let go of Ctrl right after V.
        Look(1000, ctrl: down, v: down);
        Look(1080, ctrl: down);
        Assert.False(gesture.IsComing(1005, 1139));
        Look(1130);
        Assert.False(gesture.IsComing(1005, 1400));
        // Ctrl again, a moment before V.
        Look(1450, ctrl: down);
        Assert.True(gesture.IsComing(1005, 1450));
        // Held down it says so a little later.
        Look(1480, ctrl: down, v: down);
        Look(1560, ctrl: down);
        Assert.Equal((false, true), (gesture.IsComing(1485, 1619), gesture.IsComing(1485, 1620)));
        // Shift belongs to Shift+Insert, and a click may open the menu with Paste.
        Look(1700);
        Look(1720, shift: down);
        Assert.False(gesture.IsComing(1485, 1720));
        Look(1800, click: down);
        Assert.Equal((true, false), (gesture.IsComing(1485, 1800), gesture.IsComing(1801, 1810)));
    }

    [Fact]
    public void AClick_CountsForASecond()
    {
        var gesture = new PasteGesture();
        void Look(long now, bool button = false, bool clicked = false) => gesture.Look(default, default, default, default, new(button, clicked), new(button, clicked), now);
        Look(0);
        Look(1000, button: true, clicked: true);
        Look(1080);
        Assert.True(gesture.IsPaste(900, 900, 1900));
        Assert.False(gesture.IsPaste(900, 900, 2001));
        Assert.False(gesture.IsPaste(1000, 1000, 1100));
        // Unlike the paste keys, a click did not make room for the item.
        Assert.False(gesture.IsPaste(900, 1000, 1100));
        // A menu opened, looked through and let go on Paste.
        Look(5000, button: true, clicked: true);
        Look(8000, button: true);
        Look(8016);
        Assert.True(gesture.IsPaste(4000, 4000, 8050));
    }
}
