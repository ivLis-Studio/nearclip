using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>What is on the disk (DESIGN.md §11.2): the history and the deletions in pieces, so that a change writes only a little, and an interruption at any moment loses nothing that
/// was there before.</summary>
public sealed class StoreTests : IDisposable
{
    readonly List<string> _folders = [];
    readonly List<TestPeer> _peers = [];
    readonly SerialQueue _queue = new("nearclip-store-test");
    static readonly string Device = Ids.New();

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
        _queue.Dispose();
        foreach (var folder in _folders) Directory.Delete(folder, true);
    }

    string Folder(string? copyOf = null)
    {
        var folder = Directory.CreateTempSubdirectory("nearclip-store-").FullName;
        _folders.Add(folder);
        if (copyOf is not null)
            foreach (var file in Files(copyOf)) Copy(Path.Combine(copyOf, file), Path.Combine(folder, file));
        return folder;
    }

    static List<string> Files(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f)).Order(StringComparer.Ordinal).ToList();

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, true);
    }

    static FileSecretStore Secrets(string folder) => new(Path.Combine(folder, "secrets"));

    /// <summary>Opens a store, uses it and closes it.</summary>
    T With<T>(string folder, Func<NodeStore, T> use) => _queue.Invoke(() =>
    {
        using var store = new NodeStore(folder, "Store", _queue, Secrets(folder));
        return use(store);
    });

    void With(string folder, Action<NodeStore> use) => With(folder, store => { use(store); return 0; });

    static StoredClip Item(string text, long at, bool pinned = false) => new(new Clip(Ids.New(), at, Device, "text", Text: text), "group", pinned, at, null, null, PinTs: pinned ? at : 0);

    static List<StoredClip> Items(int count, long now) => Enumerable.Range(0, count).Select(i => Item("item " + i, now - i * 60_000L)).ToList();

    static void AddAll(NodeStore store, IEnumerable<StoredClip> items)
    {
        foreach (var item in items) store.Add(item, null);
    }

    static List<string> IdsOf(IEnumerable<StoredClip> items) => items.Select(c => c.Id).ToList();

    // ---------------------------------------------------------------- the files of an older version

    /// <summary>A folder as 1.8 left it, with everything in two files, and what was in it.</summary>
    (string Folder, List<StoredClip> Items, string Deleted, string Cleared) OlderVersion()
    {
        var now = Clock.NowMs();
        var folder = Folder();
        var (vault, blobs) = (new LocalVault(Secrets(folder)), Directory.CreateDirectory(Path.Combine(folder, "blobs")).FullName);
        var items = Items(300, now);
        items[3] = items[3] with { Pinned = true, PinTs = now, Folder = "Work", FolderTs = now, Keywords = ["trip"], KeywordsTs = now, Title = "A title" };
        // It only had a file for texts above 256 KB, and formats already had one.
        items[10] = Item(new string('l', 100_000), items[10].OrderingTs);
        items[11] = Item(new string('h', 300_000), items[11].OrderingTs);
        items[12] = items[12] with { HasFormats = true };
        var image = new Clip(Ids.New(), items[13].OrderingTs, Device, "image", Mime: "image/png", Size: 4, Sha: new string('0', 64));
        items[13] = new StoredClip(image, "group", false, image.Ts, null, null);
        vault.Write(Path.Combine(blobs, items[11].Id + ".txt"), Encoding.UTF8.GetBytes(items[11].Clip.Text!));
        vault.Write(Path.Combine(blobs, items[12].Id + ".fmt"), """{"html":"<b>12</b>","rtf":null}"""u8.ToArray());
        // From before files were encrypted.
        File.WriteAllBytes(Path.Combine(blobs, image.Id + ".bin"), [1, 2, 3, 4]);
        var (deleted, cleared) = (Ids.New(), Ids.New());
        vault.Write(Path.Combine(folder, "state.json"), JsonSerializer.SerializeToUtf8Bytes(new NodeStore.PersistedState
        {
            DeviceId = Device, DeviceName = "Older", GroupId = "group", Tombstones = new() { [deleted] = now - 5, [cleared] = now - 6 }, ClearTombstones = [cleared],
        }, NodeStore.JsonOptions));
        vault.Write(Path.Combine(folder, "history.json"), JsonSerializer.SerializeToUtf8Bytes(new
        {
            clips = items.Select(c => new NodeStore.PersistedClip
            {
                Clip = c == items[11] ? c.Clip with { Text = null } : c.Clip, GroupId = c.GroupId, Pinned = c.Pinned, PinTs = c.PinTs, ReceivedAt = c.ReceivedAt, TextFile = c == items[11],
                FormatFile = c.HasFormats, Folder = c.Folder, FolderTs = c.FolderTs, Keywords = c.Keywords, KeywordsTs = c.KeywordsTs, Title = c.Title,
            }).ToList(),
        }, NodeStore.JsonOptions));
        return (folder, items, deleted, cleared);
    }

    static void HasAll(NodeStore store, List<StoredClip> items, string deleted, string cleared)
    {
        Assert.Equal(IdsOf(items), IdsOf(store.History));
        Assert.Equal(items.Select(c => (c.Clip.Text, c.Pinned, c.PinTs, c.Folder, string.Join('|', c.Keywords), c.Title, c.OrderingTs)),
            store.History.Select(c => (c.Clip.Text, c.Pinned, c.PinTs, c.Folder, string.Join('|', c.Keywords), c.Title, c.OrderingTs)));
        Assert.Equal("<b>12</b>", store.WithFormats(store.History[12]).Html);
        Assert.Equal([1, 2, 3, 4], store.ReadBlob(items[13].Id));
        Assert.Equal((false, true), (store.DeletionOf(deleted)!.Clear, store.DeletionOf(cleared)!.Clear));
    }

    [Fact]
    public void TheFilesOfAnOlderVersion_AreTakenOver()
    {
        var (folder, items, deleted, cleared) = OlderVersion();
        var before = Folder(folder);
        With(folder, store =>
        {
            HasAll(store, items, deleted, cleared);
            // The old file only goes when everything is in its new place.
            Assert.True(File.Exists(Path.Combine(folder, "history.json")));
            Assert.True(store.SaveNow());
            Assert.False(File.Exists(Path.Combine(folder, "history.json")));
        });
        Assert.InRange(Directory.GetFiles(Path.Combine(folder, "history")).Length, 5, 7);
        Assert.DoesNotContain("tombstones", Encoding.UTF8.GetString(new LocalVault(Secrets(folder)).Read(Path.Combine(folder, "state.json"))));
        With(folder, store => HasAll(store, items, deleted, cleared));
        Assert.All(Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(f => !f.Contains("secrets")), f => Assert.True(File.ReadAllBytes(f).AsSpan().StartsWith("NCV1"u8), f));

        // Ended while it was at that: some pieces are there, and the old files as well.
        var pieces = Files(folder).Where(f => f.StartsWith("history", StringComparison.Ordinal)).ToList();
        for (var some = 0; some <= pieces.Count; some++)
        {
            var interrupted = Folder(before);
            foreach (var piece in pieces.Take(some).Append(Path.Combine("tombstones", "1.json"))) Copy(Path.Combine(folder, piece), Path.Combine(interrupted, piece));
            With(interrupted, store => HasAll(store, items, deleted, cleared));
            With(interrupted, store => HasAll(store, items, deleted, cleared));
        }
    }

    /// <summary>What was deleted while the old file could not be replaced does not come back from it.</summary>
    [Fact]
    public void WhatWasDeletedSince_DoesNotComeBackFromAnOldFile()
    {
        var (folder, items, _, _) = OlderVersion();
        var before = Folder(folder);
        With(folder, store =>
        {
            store.Delete(new Tombstone(items[0].Id, Clock.NowMs()), Clock.NowMs());
            store.Remove(items[0].Id);
        });
        Copy(Path.Combine(before, "history.json"), Path.Combine(folder, "history.json"));
        With(folder, store => Assert.Equal(IdsOf(items.Skip(1)), IdsOf(store.History)));
    }

    // ---------------------------------------------------------------- interruptions and damage

    /// <summary>The changes are written file by file. After each of them Nearclip can be ended.</summary>
    [Fact]
    public void AnInterruptedChange_LosesNothingElse()
    {
        var now = Clock.NowMs();
        var (before, items) = (Folder(), Items(300, now));
        With(before, store => AddAll(store, items));
        var after = Folder(before);
        // Everything of the first piece goes, which takes its file away, a few of the others, and some are changed or new.
        var gone = items.Take(64).Concat(items.Where((_, i) => i % 50 == 7)).DistinctBy(c => c.Id).ToList();
        var (changed, added) = (items.Except(gone).Where((_, i) => i % 40 == 0).ToList(), Items(100, now + 1));
        With(after, store =>
        {
            foreach (var c in gone) store.Delete(new Tombstone(c.Id, now), now);
            store.Remove(IdsOf(gone));
            foreach (var c in changed) store.Replace(c with { Folder = "Changed", FolderTs = now });
            AddAll(store, added);
            store.State.ClipboardOrder = now;
        });
        var stays = items.Except(gone).Select(c => c.Id).ToHashSet();
        bool Differs(string file) => !File.Exists(Path.Combine(after, file)) || !File.Exists(Path.Combine(before, file)) ||
            !File.ReadAllBytes(Path.Combine(after, file)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(before, file)));
        // In the order in which they are written: deletions first, then the items, then the rest, and what has become empty goes last.
        var files = Files(before).Union(Files(after)).Where(Differs).OrderBy(f => !File.Exists(Path.Combine(after, f)) ? 3 : f.StartsWith("tomb", StringComparison.Ordinal) ? 0 : f.StartsWith("hist", StringComparison.Ordinal) ? 1 : 2).ToList();
        Assert.Contains(Path.Combine("history", "1.json"), files);
        Assert.False(File.Exists(Path.Combine(after, "history", "1.json")));
        var current = Folder(before);
        for (var done = 0; done <= files.Count; done++)
        {
            if (done > 0)
            {
                var file = files[done - 1];
                if (File.Exists(Path.Combine(after, file))) Copy(Path.Combine(after, file), Path.Combine(current, file));
                else File.Delete(Path.Combine(current, file));
            }
            With(Folder(current), store =>
            {
                var there = IdsOf(store.History);
                Assert.Equal(there.Distinct(), there);
                Assert.Subset(there.ToHashSet(), stays);
                if (done > 0) Assert.DoesNotContain(there, id => gone.Any(c => c.Id == id));
                if (done == files.Count) Assert.Equal(stays.Count + added.Count, there.Count);
                Assert.Equal(store.History.OrderByDescending(c => c.OrderingTs).Select(c => c.OrderingTs), store.History.Select(c => c.OrderingTs));
            });
        }
    }

    [Fact]
    public void ADamagedPiece_CostsOnlyWhatIsInIt()
    {
        var (folder, items) = (Folder(), Items(200, Clock.NowMs()));
        items[70] = Item(new string('x', 50_000), items[70].OrderingTs);
        With(folder, store => AddAll(store, items));
        var piece = Path.Combine(folder, "history", "2.json");
        var damaged = File.ReadAllBytes(piece);
        damaged[^1] ^= 1;
        File.WriteAllBytes(piece, damaged);
        for (var start = 0; start < 2; start++)
            With(folder, store =>
            {
                Assert.InRange(store.History.Count, 130, 140 + start);
                Assert.Subset(store.History.Select(c => c.Id).ToHashSet(), items.Take(64).Concat(items.Skip(140)).Select(c => c.Id).ToHashSet());
                store.Add(Item("goes on", Clock.NowMs()), null);
            });
        // It stays as it is, and so do the files of what is in it.
        Assert.Equal(damaged, File.ReadAllBytes(piece));
        Assert.True(File.Exists(Path.Combine(folder, "blobs", items[70].Id + ".txt")));
    }

    [Fact, UnsupportedOSPlatform("windows")]
    public void WhatCannotBeWritten_IsTriedAgain()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a folder cannot be closed like this");
        var (folder, items) = (Folder(), Items(3, Clock.NowMs()));
        With(folder, store => AddAll(store, items));
        var history = Path.Combine(folder, "history");
        File.SetUnixFileMode(history, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var store = _queue.Invoke(() => new NodeStore(folder, "Store", _queue, Secrets(folder)));
        try
        {
            var (late, piece) = (Item("late", Clock.NowMs() + 1), Path.Combine(history, "1.json"));
            var before = File.GetLastWriteTimeUtc(piece);
            Assert.False(_queue.Invoke(() => { store.Add(late, null); return store.SaveNow(); }));
            File.SetUnixFileMode(history, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            With(Folder(folder), copy => Assert.Equal(3, copy.History.Count));
            Until(() => File.GetLastWriteTimeUtc(piece) != before, "written after all", 10);
            With(Folder(folder), copy => Assert.True(copy.Has(late.Id)));
        }
        finally
        {
            File.SetUnixFileMode(history, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _queue.Invoke(store.Dispose);
        }
    }

    // ---------------------------------------------------------------- a large history

    [Fact]
    public void AChange_WritesFewKilobytes()
    {
        var a = new TestPeer("Large", keepsAll: true);
        _peers.Add(a);
        a.Node.Fill(9_990, 300);
        a.Node.SendText("formatted", html: "<b>" + new string('x', 100_000) + "</b>");
        var gone = Enumerable.Range(0, 15_000).Select(_ => Ids.New()).ToList();
        a.Node.Delete(gone);
        Until(() => a.Node.IsTombstoned(gone[^1]), "deleted");
        var (middle, old) = (a.Node.Snapshot().History[5000], a.Node.Snapshot().History[9000]);
        a.Restart();
        Dictionary<string, DateTime> Written() => Files(a.Dir).ToDictionary(f => f, f => File.GetLastWriteTimeUtc(Path.Combine(a.Dir, f)));
        long Changed(Action change)
        {
            Thread.Sleep(1200);
            var before = Written();
            change();
            Thread.Sleep(1200);
            return Written().Where(f => !before.TryGetValue(f.Key, out var at) || at != f.Value).Sum(f => new FileInfo(Path.Combine(a.Dir, f.Key)).Length);
        }
        Assert.InRange(Changed(() => a.Node.SendText("one more")), 1, 60_000);
        Assert.InRange(Changed(() => a.Node.SetPinned(middle.Id, true)), 1, 60_000);
        Assert.InRange(Changed(() => a.Node.Delete([old.Id])), 1, 120_000);
        Assert.Equal(0, Changed(() => { }));
        a.Restart();
        Assert.Equal((9_991, true, false), (a.Node.Snapshot().History.Count, a.Find(middle.Id)!.Pinned, a.Node.Has(old.Id)));
        Assert.True(a.Node.IsTombstoned(gone[0]) && a.Node.IsTombstoned(old.Id));
    }

    [Fact]
    public void OnlySoMuchIsKept_AndNoPinnedItemGoes()
    {
        var (folder, now) = (Folder(), Clock.NowMs());
        StoredClip Image(int i) => new(new Clip(Ids.New(), now - i, Device, "image", Size: 1, Sha: new string('0', 64)), "group", false, now - i, null, null);
        With(folder, store =>
        {
            (store.MaxTexts, store.MaxImages) = (50, 3);
            var (texts, images) = (Items(60, now), Enumerable.Range(0, 5).Select(Image).ToList());
            texts[59] = texts[59] with { Pinned = true };
            // Restored ones count by themselves (PROTOCOL.md §14.7).
            var restored = Items(40, now - 1).Select(c => c with { RestoredAt = now }).ToList();
            AddAll(store, [.. texts, .. images, .. restored]);
            Assert.Equal(IdsOf(texts.Skip(50).Take(9).Concat(images.Skip(3))).Order(), store.Trim().Order());
            Assert.Empty(store.Trim());
            Assert.Equal(51 + 3 + 40, store.History.Count);
            Assert.Equal((texts[49].OrderingTs, images[2].OrderingTs), (store.FullFrom(image: false), store.FullFrom(image: true)));
            // Unpinned it counts again, and there is no room for it.
            store.Replace(texts[59] with { Pinned = false });
            Assert.Equal([texts[59].Id], store.Trim());
            // By their size: a text that is too large to sync does not push out everything else.
            (store.MaxTexts, store.MaxBytes) = (1000, 5_000_000);
            var huge = Item(new string('x', 6_000_000), now + 5) with { LocalOnly = true };
            store.Add(huge, null);
            Assert.Empty(store.Trim());
            var large = Item(new string('y', 1_000_000), now + 6);
            store.Add(large, null);
            Assert.Equal(50 + 1, store.Trim().Count);
            Assert.Equal([large.Id], IdsOf(store.History.Where(c => c.RestoredAt is null && c.Clip.IsText)));
        });
    }

    /// <summary>Of those with the same time the one that came last stays the first one.</summary>
    [Fact]
    public void TheOrder_StaysTheSame()
    {
        var (folder, now) = (Folder(), Clock.NowMs());
        var items = Enumerable.Range(0, 200).Select(i => Item("same time " + i, now - i / 10)).ToList();
        var order = With(folder, store =>
        {
            AddAll(store, items);
            foreach (var c in items.Where((_, i) => i % 7 == 0)) store.Replace(c with { Title = "changed" });
            return IdsOf(store.History);
        });
        With(folder, store =>
        {
            Assert.Equal(order, IdsOf(store.History));
            foreach (var c in items.Where((_, i) => i % 3 == 0)) Assert.True(store.Remove(c.Id));
            Assert.Equal(order.Where(id => items.FindIndex(c => c.Id == id) % 3 != 0), IdsOf(store.History));
        });
    }
}
