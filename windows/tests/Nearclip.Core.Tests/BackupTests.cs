using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>Backups (PROTOCOL.md §14.7): the files of spec/backup-vectors.json, files that are cut off, changed or made to do harm, and
/// what restored items do afterwards.</summary>
public sealed class BackupTests : IDisposable
{
    const string Password = "비밀번호 1234";
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name, FakeClock? clock = null)
    {
        var p = new TestPeer(name, clock: clock, app: "1.7.0");
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    static IReadOnlyList<StoredClip> History(TestPeer p) => p.Node.Snapshot().History;

    static StoredClip? Find(TestPeer p, string id) => History(p).FirstOrDefault(c => c.Id == id);

    static byte[] Write(TestPeer p, bool images = true, IProgress<double>? progress = null)
    {
        using var file = new MemoryStream();
        p.Node.WriteBackup(file, Password, images, progress, TestContext.Current.CancellationToken);
        return file.ToArray();
    }

    static BackupFile Open(byte[] file, string password = Password) =>
        NearclipNode.ReadBackup(new MemoryStream(file), password, cancel: TestContext.Current.CancellationToken);

    static RestoreResult Restore(TestPeer p, byte[] file)
    {
        using var backup = Open(file);
        return p.Node.RestoreBackup(backup, cancel: TestContext.Current.CancellationToken);
    }

    static BackupError? ErrorOf(byte[] file, string password = Password)
    {
        try
        {
            Open(file, password).Dispose();
            return null;
        }
        catch (BackupException e) { return e.Error; }
    }

    /// <summary>A backup with entries as they are given, however wrong they are.</summary>
    static byte[] Made(params (string Entry, byte[]? Picture)[] entries)
    {
        using var file = new MemoryStream();
        using (var writer = new BackupWriter(file, Password))
        {
            writer.WriteJson(Encoding.UTF8.GetBytes($$"""{"t":"backup","v":1,"created":1798126208000,"app":"1.7.0","platform":"mac","clips":{{entries.Length}},"pinned":0,"images":0}"""));
            foreach (var (entry, picture) in entries)
            {
                writer.WriteJson(Encoding.UTF8.GetBytes(entry));
                if (picture is null) continue;
                using var doc = JsonDocument.Parse(entry);
                writer.WritePicture(doc.RootElement.GetProperty("clip").GetProperty("id").GetString()!, picture);
            }
            writer.WriteJson(Encoding.UTF8.GetBytes($$"""{"t":"end","clips":{{entries.Length}}}"""));
        }
        return file.ToArray();
    }

    static string Entry(string id, string clip, string rest = "") =>
        $$"""{"t":"clip","clip":{"id":"{{id}}","ts":1798000000000,"src":"11111111-2222-4333-8444-555555555555",{{clip}}},"at":1798000000000{{rest}}}""";

    /// <summary>Where each record of a file starts, and the end.</summary>
    static List<int> Records(byte[] file)
    {
        var at = 9 + (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(5));
        var starts = new List<int> { at };
        while (at < file.Length) starts.Add(at += 4 + (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at)));
        return starts;
    }

    // ---------------------------------------------------------------- the file

    public static TheoryData<string> Vectors()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "backup-vectors.json")));
        return new TheoryData<string>(doc.RootElement.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("name").GetString()!));
    }

    [Theory]
    [MemberData(nameof(Vectors))]
    public void FilesOfTheReference_AreReadTheSameWay(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "backup-vectors.json")));
        var vector = doc.RootElement.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
        var file = Convert.FromBase64String(vector.GetProperty("file").GetString()!);
        var password = vector.GetProperty("password").GetString()!;
        var expected = vector.GetProperty("out");
        if (WireJson.Str(expected, "error") is { } error)
        {
            Assert.Equal(error, ErrorOf(file, password)?.ToString().ToLowerInvariant());
            return;
        }
        using var backup = Open(file, password);
        var manifest = expected.GetProperty("manifest");
        Assert.Equal((WireJson.Long(manifest, "clips"), WireJson.Long(manifest, "pinned"), WireJson.Long(manifest, "images"), WireJson.Long(manifest, "created"), "1.7.0", "mac"),
            (backup.Summary.Clips, backup.Summary.Pinned, backup.Summary.Images, backup.Summary.Created, backup.Summary.App, backup.Summary.Platform));
        var a = Peer("Vectors");
        Assert.Equal(new RestoreResult(expected.GetProperty("clips").GetArrayLength(), 0, 0), a.Node.RestoreBackup(backup, cancel: TestContext.Current.CancellationToken));
        foreach (var entry in expected.GetProperty("clips").EnumerateArray())
        {
            var clip = entry.GetProperty("clip");
            var sc = a.Node.WithFormats(Find(a, clip.GetProperty("id").GetString()!)!);
            foreach (var (key, value) in new[] { ("text", sc.Clip.Text), ("html", sc.Clip.Html), ("rtf", sc.Clip.Rtf), ("app", sc.Clip.App), ("sha", sc.Clip.Sha), ("src", sc.Clip.Src) })
                Assert.Equal(WireJson.Str(clip, key), value);
            foreach (var (key, value) in new[] { ("title", sc.Title), ("imageText", sc.ImageText), ("srcName", sc.SrcName), ("srcPlatform", sc.SrcPlatform) })
                Assert.Equal(WireJson.Str(entry, key), value);
            Assert.Equal((WireJson.Long(entry, "at"), WireJson.Long(clip, "ts"), WireJson.Bool(clip, "snippet") == true), (sc.OrderingTs, sc.Clip.Ts, sc.Clip.IsSnippet));
            Assert.Equal((WireJson.Prop(entry, "pin") is { } pin ? WireJson.Long(pin, "ts") : 0, WireJson.Prop(entry, "pin") is not null), (sc.PinTs, sc.Pinned));
            Assert.Equal(WireJson.Prop(entry, "folder") is { } folder ? (WireJson.Str(folder, "name"), WireJson.Long(folder, "ts")) : ("", 0), (sc.Folder, sc.FolderTs));
            if (WireJson.Str(entry, "blob") is { } blob) Assert.Equal(Convert.FromBase64String(blob), a.Node.ReadBlob(sc.Id));
        }
    }

    [Fact]
    public void ABackup_HoldsEachContentOnce_AsItsPinnedOrNewestCopy()
    {
        var clock = new FakeClock();
        var a = Peer("A", clock);
        StoredClip Copy(string text)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            return a.Node.SendText(text)!;
        }
        var pinned = Copy("copied three times");
        a.Node.SetPinned(pinned.Id, true);
        Copy("copied three times");
        Copy("copied twice");
        Copy("copied three times");
        var newest = Copy("copied twice");
        Until(() => Find(a, pinned.Id)!.Pinned, "pinned");
        Assert.Equal(new BackupSummary(2, 1, 0, 0), a.Node.BackupContents());

        var b = Peer("B", clock);
        Assert.Equal(new RestoreResult(2, 0, 0), Restore(b, Write(a)));
        Assert.Equal([newest.Id, pinned.Id], History(b).Select(c => c.Id));
    }

    [Fact]
    public void WhatIsWritten_ComesBackTheSame_WithoutAnythingSecret()
    {
        var a = Peer("Old PC");
        var plain = a.Node.SendText("a plain text", html: "<b>a plain text</b>", rtf: Encoding.ASCII.GetBytes(@"{\rtf1 a}"), app: "Safari")!;
        var link = a.Node.SendText("https://example.com/a")!;
        Assert.True(a.Node.SetTitle(link.Id, "Example"));
        var snippet = a.Node.SaveSnippet("a snippet", "주소")!;
        var picture = NcCrypto.Random(2 * Wire.ChunkSize + 5);
        var image = a.Node.SendImage(picture, "image/png", 30, 20)!;
        Assert.True(a.Node.StoreImageText("Invoice", image.Id));
        a.Node.SendText("482915", otp: true);
        a.Node.SendText("4242 4242 4242 4242", detectSensitive: true);
        a.Node.AddLocalOnly("text", new string('x', Wire.MaxText + 1), null, null);
        Assert.Equal(new BackupSummary(4, 1, 1, picture.Length), a.Node.BackupContents());
        Assert.Equal(new BackupSummary(3, 1, 0, 0), a.Node.BackupContents(includeImages: false));

        var steps = new List<double>();
        var file = Write(a, progress: new Steps(steps));
        var made = a.Node.WriteBackup(Stream.Null, Password, cancel: TestContext.Current.CancellationToken);
        Assert.Equal((4, 1, 1, "1.7.0", "cli"), (made.Clips, made.Pinned, made.Images, made.App, made.Platform));
        Assert.Equal(steps.Order(), steps);
        Assert.Equal((0, 1), (steps[0], steps[^1]));
        Assert.Equal("NCBK\u0001", Encoding.ASCII.GetString(file, 0, 5));
        foreach (var secret in new[] { "a plain text", "example", "Invoice", "Old PC" }) Assert.Equal(-1, file.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)));
        // Two backups of the same history have nothing in common.
        Assert.NotEqual(file.AsSpan(20).ToArray(), Write(a).AsSpan(20).ToArray());
        Assert.Equal(3, Restore(Peer("Without images"), Write(a, images: false)).Added);

        var b = Peer("New PC");
        Assert.Equal(BackupError.Password, ErrorOf(file, Password + " "));
        Assert.Equal(new RestoreResult(4, 0, 0), Restore(b, file));
        Assert.Equal(4, b.Wait<NodeEvent.Restored>("event").Result.Added);
        foreach (var sc in History(a).Where(c => !c.LocalOnly && c.Clip.IsPinnable))
        {
            var back = Find(b, sc.Id)!;
            Assert.Equal(sc.Clip with { HistoryFor = null, Recipients = null }, back.Clip with { HistoryFor = null, Recipients = null });
            Assert.Equal((sc.OrderingTs, sc.Pinned, sc.PinTs, sc.Folder, sc.FolderTs, sc.Title, sc.ImageText, "Old PC", "cli"),
                (back.OrderingTs, back.Pinned, back.PinTs, back.Folder, back.FolderTs, back.Title, back.ImageText, back.SrcName, back.SrcPlatform));
            Assert.NotNull(back.RestoredAt);
        }
        Assert.Equal(picture, b.Node.ReadBlob(image.Id));
        Assert.Equal((plain.Id, snippet.Id), (Find(b, plain.Id)!.Id, Find(b, snippet.Id)!.Id));
        Assert.Equal(new RestoreResult(0, 4, 0), Restore(b, file));
        b.Restart();
        Assert.Equal(4, History(b).Count(c => c.RestoredAt is not null));
    }

    sealed class Steps(List<double> seen) : IProgress<double>
    {
        public void Report(double value) => seen.Add(value);
    }

    /// <summary>Whatever is missing, nothing is restored: at the end of every record, and inside every one.</summary>
    [Fact]
    public void AFileThatIsCutOff_IsDamaged_WhereverTheCutIs()
    {
        var a = Peer("Cut");
        a.Node.SendText("one");
        a.Node.SendImage(NcCrypto.Random(2 * Wire.ChunkSize + 5), "image/png");
        a.Node.SaveSnippet("two");
        var file = Write(a);
        var records = Records(file);
        Assert.Equal((file.Length, 8), (records[^1], records.Count - 1)); // the manifest, three items, three pieces of the picture, the end
        Assert.Null(ErrorOf(file));
        foreach (var cut in records.SkipLast(1).SelectMany(at => new[] { at, at + 1, at + 4, at + 20, at + 30 }).Append(file.Length - 1))
            Assert.Equal((cut, BackupError.Damaged), (cut, ErrorOf(file[..cut])));
        foreach (var cut in new[] { 0, 1, 4, 8 }) Assert.Equal(BackupError.Format, ErrorOf(file[..cut]));
        foreach (var cut in new[] { 9, 20, records[0] - 1 }) Assert.Equal(BackupError.Damaged, ErrorOf(file[..cut]));

        // A record that is missing, twice there, in another place, or changed. And something behind the end.
        byte[] Record(int i) => file[records[i]..records[i + 1]];
        byte[] Of(params int[] order) => [.. file[..records[0]], .. order.SelectMany(Record)];
        Assert.Null(ErrorOf(Of(0, 1, 2, 3, 4, 5, 6, 7)));
        foreach (var order in new int[][] { [0, 2, 3, 4, 5, 6, 7], [0, 1, 1, 2, 3, 4, 5, 6, 7], [0, 1, 2, 4, 3, 5, 6, 7], [0, 7], [0, 1, 2, 3, 4, 5, 6, 7, 7] })
            Assert.Equal(BackupError.Damaged, ErrorOf(Of(order)));
        Assert.Equal(BackupError.Damaged, ErrorOf([.. file, 0]));
        for (var i = 1; i < 8; i++)
        {
            var changed = (byte[])file.Clone();
            changed[records[i] + 10] ^= 1;
            Assert.Equal(BackupError.Damaged, ErrorOf(changed));
        }
        // The header is part of what is locked, and its numbers cannot keep the device busy.
        byte[] Header(string json) => [.. "NCBK\u0001"u8, .. Size(json.Length), .. Encoding.UTF8.GetBytes(json), .. file[records[0]..]];
        static byte[] Size(int length) { var size = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(size, length); return size; }
        var header = Encoding.UTF8.GetString(file, 9, records[0] - 9);
        Assert.Null(ErrorOf(Header(header)));
        Assert.Equal(BackupError.Password, ErrorOf(Header(header + " ")));
        foreach (var bad in new[] { "{}", "[]", "nonsense", header.Replace("600000", "0"), header.Replace("600000", "5000001"), header.Replace("600000", "\"600000\""), header.Replace("sha256", "sha1"), new string(' ', 5000) + header })
            Assert.Equal((bad, BackupError.Damaged), (bad, ErrorOf(Header(bad))));
    }

    /// <summary>A file with the right password can still say anything.</summary>
    [Fact]
    public void WhatAFileSays_IsChecked()
    {
        var clock = new FakeClock();
        var a = Peer("Careful", clock);
        var ids = Enumerable.Range(0, 20).Select(_ => Ids.New()).ToArray();
        var picture = NcCrypto.Random(1000);
        string Image(string mime, long size, string? sha = null) => $$""" "kind":"image","mime":"{{mime}}","size":{{size}},"sha":"{{sha ?? Hex.Encode(NcCrypto.Sha256(picture))}}" """;
        var far = clock.Now + Wire.DayMs;
        var result = Restore(a, Made(
            (Entry(ids[0], """ "kind":"text","text":"482915","otp":true """), null),
            (Entry(ids[1], """ "kind":"text","text":"4242 4242 4242 4242","sensitive":"card" """), null),
            (Entry(ids[2], """ "kind":"video","text":"unknown" """), null),
            (Entry(ids[3], """ "kind":"text" """), null),
            (Entry(ids[4], $$""" "kind":"text","text":"{{new string('x', Wire.MaxText + 1)}}" """), null),
            (Entry(ids[5], Image("image/svg+xml", 1000)), picture),
            (Entry(ids[12], """ "kind":"text","text":"half a character \ud800" """), null),
            // These stay, without what is wrong with them.
            (Entry(ids[6], """ "kind":"text","text":"from the future","recipients":["11111111-2222-4333-8444-555555555555"],"receipt":true """,
                ""","title":"No link","srcName":"Mac\u202e\nBook","srcPlatform":5,"pin":{"pinned":true,"ts":9223372036854775807},"folder":{"name":"x","ts":"5"}""").Replace("\"at\":1798000000000", "\"at\":" + far), null),
            (Entry(ids[7], """ "kind":"text","text":"from long ago" """).Replace("\"at\":1798000000000", "\"at\":-9000000000000000000"), null),
            (Entry(ids[8], """ "kind":"text","text":"https://example.com" """, $$""","title":"{{new string('t', 500)}}","folder":{"name":"{{new string('f', 500)}}","ts":5}"""), null),
            (Entry(ids[9], Image("image/png", 1000), ""","imageText":"Card\n4242 4242 4242 4242" """), picture)));
        Assert.Equal(new RestoreResult(4, 0, 7), result);
        Assert.InRange(Find(a, ids[6])!.OrderingTs, clock.Now - 10_000, clock.Now);
        Assert.Equal((false, 0L, "", null, "Mac Book", null, true, true), Find(a, ids[6]) is { } future
            ? (future.Pinned, future.PinTs, future.Folder, future.Title, future.SrcName, future.SrcPlatform, future.Clip.Recipients is null, future.Clip.Receipt is null) : default);
        Assert.Equal(0, Find(a, ids[7])!.OrderingTs);
        Assert.Equal((200, 40), (Find(a, ids[8])!.Title!.Length, Find(a, ids[8])!.Folder.Length));
        Assert.Equal("", Find(a, ids[9])!.ImageText);
        // Restoring did not count as copying something.
        Assert.Equal(0, a.Node.LastClipboardAction);

        // Not what the reference would write: damaged, before anything is restored.
        var good = (Entry(ids[10], """ "kind":"text","text":"good" """), (byte[]?)null);
        foreach (var (entry, blob) in new (string, byte[]?)[]
                 {
                     ("""{"t":"clip"}""", null), ("""{"t":"clip","clip":5}""", null), (Entry("../x", """ "kind":"text","text":"x" """), null),
                     (Entry(ids[11], """ "kind":"text","text":"x" """), picture),
                     (Entry(ids[11], Image("image/png", 999)), picture), (Entry(ids[11], Image("image/png", 1001)), picture), (Entry(ids[11], Image("image/png", 1000)), null),
                     (Entry(ids[11], Image("image/png", 1000, new string('0', 64))), picture), (Entry(ids[11], Image("image/png", 0)), null), (Entry(ids[11], Image("image/png", long.MaxValue)), picture),
                 })
            Assert.Equal((entry, BackupError.Damaged), (entry, ErrorOf(Made(good, (entry, blob), good))));
        // What a later version of the format may add is left alone.
        Assert.Null(ErrorOf(Made(good, ("""{"t":"clip","clip":{"id":"0b7f6a0e-1111-4a6b-8c2d-000000000001","ts":1,"src":"11111111-2222-4333-8444-555555555555","kind":"text","text":"x","new":[1]},"new":{}}""", null))));
    }

    /// <summary>Bytes that are no UTF-8, in every part of a file. .NET only notices them when it reads the text, with an exception of another
    /// kind. One flipped bit in the header is enough.</summary>
    [Fact]
    public void BytesThatAreNoText_AreDamage()
    {
        var good = Made((Entry(Ids.New(), """ "kind":"text","text":"good" """), null));
        for (var at = 9; at < Records(good)[0]; at++)
        {
            var flipped = good.ToArray();
            flipped[at] ^= 0x80;
            Assert.Equal((at, BackupError.Damaged), (at, ErrorOf(flipped)));
        }
        foreach (var text in new[] { "{\"t\":\"backup\",\"v\":1,\"app\":\"?\"}", "{\"t\":\"?\"}", "{\"?\":1,\"t\":\"clip\"}", "{\"t\":\"end\",\"clips\":0,\"x\":\"?\"}" })
        {
            using var file = new MemoryStream();
            using (var writer = new BackupWriter(file, Password))
            {
                if (!text.Contains("backup")) writer.WriteJson("""{"t":"backup","v":1}"""u8.ToArray());
                writer.WriteJson(Encoding.ASCII.GetBytes(text).Select(b => b == '?' ? (byte)0xFF : b).ToArray());
                writer.WriteJson("""{"t":"end","clips":0}"""u8.ToArray());
            }
            Assert.Equal((text, BackupError.Damaged), (text, ErrorOf(file.ToArray())));
        }
    }

    /// <summary>One picture that cannot be read any more does not spoil the backup.</summary>
    [Fact]
    public void ABrokenPicture_IsLeftOut()
    {
        var a = Peer("Broken");
        var good = a.Node.SendImage(NcCrypto.Random(1000), "image/png")!;
        var broken = a.Node.SendImage(NcCrypto.Random(1000), "image/png")!;
        var gone = a.Node.SendImage(NcCrypto.Random(1000), "image/png")!;
        a.Node.SendText("a text");
        string Stored(StoredClip sc) => Path.Combine(a.Dir, "blobs", sc.Id + ".bin");
        var data = File.ReadAllBytes(Stored(broken));
        data[^1] ^= 1;
        File.WriteAllBytes(Stored(broken), data);
        File.Delete(Stored(gone));
        var b = Peer("Restored");
        Assert.Equal(new RestoreResult(2, 0, 0), Restore(b, Write(a)));
        Assert.NotNull(Find(b, good.Id));
    }

    // ---------------------------------------------------------------- restored items

    [Fact]
    public void KnownItems_StayAsTheyAre_AndGetPinned()
    {
        var a = Peer("Old");
        var text = a.Node.SaveSnippet("the same text", "Work")!;
        var picture = NcCrypto.Random(500);
        var image = a.Node.SendImage(picture, "image/png")!;
        a.Node.SetPinned(image.Id, true);
        a.Node.SetFolder([image.Id], "Pictures");
        var both = a.Node.SendText("known by its id")!;
        Until(() => Find(a, image.Id) is { Pinned: true, Folder: "Pictures" }, "pinned");
        var file = Write(a);

        var b = Peer("New");
        var sameText = b.Node.SendText("the same text")!;
        var sameImage = b.Node.SendImage(picture, "image/png")!;
        b.Node.SetFolder([sameImage.Id], "Mine");
        using var peer = new ScriptedMember(b, features: true);
        peer.Next("inv");
        // A code with the same digits goes away by itself: it is not the item of the backup.
        var digits = a.Node.SendText("482915")!;
        b.Node.SendText("482915", otp: true);
        Assert.Equal(new RestoreResult(1, 2, 0), Restore(b, file));
        Assert.Equal((true, "Work"), Find(b, sameText.Id) is { } t ? (t.Pinned, t.Folder) : default);
        // Its own folder stays.
        Assert.Equal((true, "Mine"), Find(b, sameImage.Id) is { } i ? (i.Pinned, i.Folder) : default);
        Assert.Null(Find(b, text.Id));
        Assert.NotNull(Find(b, both.Id));
        Assert.Equal(new RestoreResult(1, 3, 0), Restore(b, Write(a)));
        Assert.NotNull(Find(b, digits.Id));
        // The others hear of the pins and the folder.
        var messages = peer.Sync();
        Assert.Equal(new[] { sameText.Id, sameImage.Id }.Order(), messages.Where(m => WireJson.Str(m, "t") == "pin").SelectMany(m => WireJson.Arr(m, "items")).Select(x => WireJson.Str(x, "id")!).Order());
        Assert.Contains(messages.Where(m => WireJson.Str(m, "t") == "folder").SelectMany(m => WireJson.Arr(m, "items")), x => WireJson.Str(x, "id") == sameText.Id && WireJson.Str(x, "name") == "Work");
    }

    /// <summary>Restored items stay here. A pinned one goes to the other devices like a new snippet, also when it is pinned later.</summary>
    [Fact]
    public void OnlyPinnedItems_LeaveThisDevice()
    {
        var a = Peer("Old");
        var pinned = a.Node.SendImage(NcCrypto.Random(500), "image/png")!;
        a.Node.SetPinned(pinned.Id, true);
        a.Node.SetFolder([pinned.Id], "Work");
        var unpinned = a.Node.SendText("https://example.com")!;
        a.Node.SetPinned(unpinned.Id, true);
        a.Node.SetPinned(unpinned.Id, false); // it has a pin change, but is not pinned
        a.Node.SetTitle(unpinned.Id, "Example");
        Until(() => Find(a, pinned.Id)?.Pinned == true && Find(a, unpinned.Id) is { Pinned: false, PinTs: > 0 }, "pins");
        var file = Write(a);

        var b = Peer("New");
        using var peer = new ScriptedMember(b, features: true, app: "1.7.0");
        using var older = new ScriptedMember(b, features: false);
        peer.Next("inv");
        older.Next("inv");
        Assert.Equal(2, Restore(b, file).Added);
        foreach (var p in new[] { peer, older })
        {
            var message = Assert.Single(p.Sync(), m => WireJson.Str(m, "t") == "clip");
            Assert.Equal((pinned.Id, false), (WireJson.Str(WireJson.Prop(message, "clip")!.Value, "id"), WireJson.Bool(message, "live")));
            if (p != peer) continue;
            Assert.Equal((true, Find(a, pinned.Id)!.PinTs), (WireJson.Bool(WireJson.Prop(message, "pin")!.Value, "pinned"), WireJson.Long(WireJson.Prop(message, "pin")!.Value, "ts")));
            Assert.Equal("Work", WireJson.Str(WireJson.Prop(message, "folder")!.Value, "name"));
        }
        // Not on request, not in an inventory, and nothing about it either.
        peer.Send(WireJson.Want([unpinned.Id]));
        peer.Send(WireJson.Inventory([new InvEntry(unpinned.Id, 1, 1000)], []));
        b.Node.SetFolder([unpinned.Id], "Links");
        Assert.Equal(["pong"], peer.Sync().Select(m => WireJson.Str(m, "t")));
        using (var late = new ScriptedMember(b, features: true, app: "1.7.0"))
            Assert.Equal([pinned.Id], WireJson.Arr(late.Next("inv"), "clips").Select(x => WireJson.Str(x, "id")));
        // Pinned later: now it goes to them as a whole.
        b.Node.SetPinned(unpinned.Id, true);
        var now = peer.Next("clip");
        Assert.Equal((unpinned.Id, "Links"), (WireJson.Str(WireJson.Prop(now, "clip")!.Value, "id"), WireJson.Str(WireJson.Prop(now, "folder")!.Value, "name")));
        Assert.Equal("Example", WireJson.Str(WireJson.Arr(peer.Next("title"), "items").Single(), "title"));
        // From then on it is one like any other: unpinning it is told as well.
        b.Node.SetPinned(unpinned.Id, false);
        Assert.False(WireJson.Bool(WireJson.Arr(peer.Next("pin"), "items").Single(), "pinned"));
        Assert.False(Find(b, unpinned.Id)!.StaysHere);
    }

    [Fact]
    public void Retention_AndClearing_CountFromTheRestore()
    {
        var clock = new FakeClock(-(long)TimeSpan.FromDays(90).TotalMilliseconds);
        var a = Peer("Old", clock);
        var old = a.Node.SendText("three months old")!;
        var file = Write(a);
        clock.Advance(TimeSpan.FromDays(90));

        var now = new FakeClock();
        var b = Peer("New", now);
        b.Node.SetRetention(7, 7, maxTexts: 2);
        foreach (var i in Enumerable.Range(0, 3)) b.Node.SendText("copied here " + i);
        b.Node.ClearHistory();
        Until(() => b.Node.ClearMarkerId is not null, "cleared before");
        now.Advance(TimeSpan.FromMinutes(10));
        foreach (var i in Enumerable.Range(3, 2)) b.Node.SendText("copied here " + i);
        now.Advance(TimeSpan.FromMinutes(1));
        // The marker does not keep it out, and it pushes nothing out, although only two items are kept.
        Assert.Equal(1, Restore(b, file).Added);
        now.Advance(TimeSpan.FromMinutes(10));
        Thread.Sleep(1200);
        Assert.Equal(3, History(b).Count);
        Assert.Equal(old.OrderingTs, Find(b, old.Id)!.OrderingTs);
        // Somebody cleared the history after those copies and before the restore, which this device hears of only now.
        using (var peer = new ScriptedMember(b, features: true))
        {
            peer.Send(WireJson.Clear(Ids.New(), (long)TimeSpan.FromMinutes(10.5).TotalMilliseconds));
            peer.Sync();
            Assert.Equal([old.Id], History(b).Select(c => c.Id));
        }
        now.Advance(TimeSpan.FromDays(6));
        Thread.Sleep(1200);
        Assert.NotNull(Find(b, old.Id));
        now.Advance(TimeSpan.FromDays(1.1));
        Until(() => Find(b, old.Id) is null, "a week after it was restored");
        Assert.Equal(1, Restore(b, file).Added);
        b.Node.ClearHistory();
        Until(() => Find(b, old.Id) is null, "cleared with the rest");
    }

    /// <summary>The user deleted something and brings it back from the backup: restoring is the newer wish, whether this device had heard
    /// of the deletion or hears of it later.</summary>
    [Fact]
    public void DeletedItems_ComeBackUnderANewId()
    {
        var a = Peer("Old");
        var text = a.Node.SendText("a text")!;
        var snippet = a.Node.SaveSnippet("a snippet", "Work")!;
        var image = a.Node.SendImage(NcCrypto.Random(500), "image/png")!;
        var file = Write(a);
        var picture = a.Node.ReadBlob(image.Id);

        var b = Peer("New");
        b.Node.Delete([snippet.Id]);
        Until(() => b.Node.IsTombstoned(snippet.Id), "deleted");
        using var peer = new ScriptedMember(b, features: true, app: "1.7.0");
        peer.Next("inv");
        var before = Clock.NowMs() - 60_000;
        Assert.Equal(3, Restore(b, file).Added);
        var renewed = History(b).Single(c => c.Clip.IsSnippet);
        Assert.NotEqual(snippet.Id, renewed.Id);
        Assert.Equal((true, "Work", snippet.OrderingTs), (renewed.Pinned, renewed.Folder, renewed.OrderingTs));
        Assert.InRange(renewed.PinTs, before + 60_000, Clock.NowMs());
        Assert.Equal(renewed.Id, WireJson.Str(WireJson.Prop(peer.Next("clip"), "clip")!.Value, "id"));

        // Deletions from before the restore arrive with another device's inventory.
        b.Mark();
        peer.Send(WireJson.Inventory([], [new IdTs(text.Id, before), new IdTs(image.Id, before)]));
        peer.Sync();
        Assert.Equal(["a snippet", "a text", null], History(b).Select(c => c.Clip.Text).OrderBy(t => t is null).ThenBy(t => t));
        Assert.DoesNotContain(History(b), c => c.Id == text.Id || c.Id == image.Id);
        Assert.Equal(picture, b.Node.ReadBlob(History(b).Single(c => c.Clip.IsImage).Id));
        Assert.Equal(3, b.Node.Snapshot().History.Count(c => c.RestoredAt is not null));
        b.Wait<NodeEvent.ClipAdded>("under its new id", e => e.Clip.Clip.Text == "a text" && !e.Live && !e.Apply);
        // A deletion after the restore is one, wherever it is made.
        peer.Send(WireJson.Delete([new IdTs(History(b).Single(c => c.Clip.Text == "a text").Id, Clock.NowMs())]));
        peer.Sync();
        Assert.DoesNotContain(History(b), c => c.Clip.Text == "a text");
        b.Node.Delete(History(b).Select(c => c.Id));
        Until(() => History(b).Count == 0, "all deleted here");
    }

    /// <summary>A deletion that is older than the restore takes the item away once at most: it goes on under a new id, and whoever deletes
    /// that one knew it.</summary>
    [Fact]
    public void ADeletionFromBeforeTheRestore_IsAnsweredOnce()
    {
        var a = Peer("Old");
        var early = a.Node.SaveSnippet("deleted before the restore")!;
        var snippet = a.Node.SaveSnippet("Baker Street", "Work")!;
        var image = a.Node.SendImage(NcCrypto.Random(500), "image/png")!;
        var file = Write(a);
        var b = Peer("New");
        b.Node.Delete([early.Id]);
        Until(() => b.Node.IsTombstoned(early.Id), "deleted");
        Assert.Equal(3, Restore(b, file).Added);
        var before = Clock.NowMs() - 60_000;
        string again, picture;
        using (var behind = new ScriptedMember(b, features: true, app: "1.7.0"))
        using (var other = new ScriptedMember(b, features: true, app: "1.7.0"))
        {
            foreach (var peer in new[] { behind, other }) peer.Next("inv");
            // With an inventory, or passed on by a device that had the item too.
            behind.Send(WireJson.Inventory([], [new IdTs(snippet.Id, before)]));
            behind.Send(WireJson.Delete([new IdTs(image.Id, before)]));
            behind.Sync();
            Assert.DoesNotContain(History(b), c => c.Id == snippet.Id || c.Id == image.Id);
            var (text, kept) = (History(b).Single(c => c.Clip.Text == "Baker Street"), History(b).Single(c => c.Clip.IsImage));
            Assert.Equal((true, "Work", true, false), (text.Pinned, text.Folder, text.PinTs > before, text.StaysHere));
            Assert.True(kept.StaysHere);
            Assert.Equal([text.Id], other.Sync().Where(m => WireJson.Str(m, "t") == "clip").Select(m => WireJson.Str(WireJson.Prop(m, "clip")!.Value, "id")));
            // The one that had a new id from the restore on is known by it only since then.
            behind.Send(WireJson.Delete([new IdTs(History(b).Single(c => c.Clip.Text == early.Clip.Text).Id, before)]));
            behind.Sync();
            Assert.DoesNotContain(History(b), c => c.Clip.Text == early.Clip.Text);
            (again, picture) = (text.Id, kept.Id);
        }
        b.Restart();
        using (var behind = new ScriptedMember(b, features: true, app: "1.7.0"))
        {
            behind.Next("inv");
            behind.Send(WireJson.Delete([new IdTs(again, before)]));
            behind.Sync();
            Assert.Equal([picture], History(b).Select(c => c.Id));
            behind.Send(WireJson.Inventory([], [new IdTs(picture, before)]));
            behind.Sync();
            Assert.Empty(History(b));
        }
    }

    [Fact]
    public void Restoring_CanBeStopped()
    {
        var a = Peer("Old");
        foreach (var i in Enumerable.Range(0, 50)) a.Node.SendText("text " + i);
        var file = Write(a);
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => a.Node.WriteBackup(new MemoryStream(), Password, progress: new Stop(stop, 0.5), cancel: stop.Token));
        var b = Peer("New");
        using var backup = Open(file);
        using var stop2 = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => b.Node.RestoreBackup(backup, new Stop(stop2, 0.5), stop2.Token));
        var restored = b.Wait<NodeEvent.Restored>("what was restored until then").Result.Added;
        Assert.InRange(restored, 1, 49);
        Assert.Equal(new RestoreResult(50 - restored, restored, 0), b.Node.RestoreBackup(backup, cancel: TestContext.Current.CancellationToken));
    }

    sealed class Stop(CancellationTokenSource source, double at) : IProgress<double>
    {
        public void Report(double value) { if (value >= at) source.Cancel(); }
    }

    [Fact]
    public void AnOlderBackup_StaysUntilTheNewOneIsComplete()
    {
        var a = Peer("Saver");
        a.Node.SendText("first");
        var cancel = TestContext.Current.CancellationToken;
        var folder = Directory.CreateTempSubdirectory("nearclip-backup-").FullName;
        try
        {
            var path = Path.Combine(folder, "Nearclip.nearclip");
            Assert.Equal(1, a.Node.SaveBackup(path, Password, cancel: cancel).Clips);
            var first = File.ReadAllBytes(path);
            foreach (var i in Enumerable.Range(0, 50)) a.Node.SendText("text " + i);
            using var stop = new CancellationTokenSource();
            Assert.ThrowsAny<OperationCanceledException>(() => a.Node.SaveBackup(path, Password, progress: new Stop(stop, 0.5), cancel: stop.Token));
            Assert.ThrowsAny<IOException>(() => a.Node.SaveBackup(Path.Combine(folder, "gone", "Nearclip.nearclip"), Password, cancel: cancel));
            Assert.Equal([path], Directory.GetFileSystemEntries(folder));
            Assert.Equal(first, File.ReadAllBytes(path));
            Assert.Equal(51, a.Node.SaveBackup(path, Password, cancel: cancel).Clips);
            using var backup = Open(File.ReadAllBytes(path));
            Assert.Equal(51, backup.Summary.Clips);
            Assert.Equal([path], Directory.GetFileSystemEntries(folder));
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>What can be said without the password: nobody types one for a file that is no backup.</summary>
    [Fact]
    public void AFileThatIsNoBackup_ShowsBeforeThePassword()
    {
        var a = Peer("Checker");
        a.Node.SendText("text");
        var file = Write(a);
        static BackupError? Check(byte[] file)
        {
            try
            {
                NearclipNode.CheckBackup(new MemoryStream(file));
                return null;
            }
            catch (BackupException e) { return e.Error; }
        }
        Assert.Null(Check(file));
        Assert.Null(Check(file[..^1])); // that takes the password to find out
        Assert.Equal(BackupError.Format, Check([]));
        Assert.Equal(BackupError.Format, Check(Encoding.UTF8.GetBytes("a text file, renamed")));
        Assert.Equal(BackupError.Version, Check([.. file[..4], 2, .. file[5..]]));
        Assert.Equal(BackupError.Damaged, Check(file[..40]));
    }
}

/// <summary>Measures memory, so nothing else may run at the same time.</summary>
[CollectionDefinition(nameof(Alone), DisableParallelization = true)]
public sealed class Alone;

[Collection(nameof(Alone))]
public sealed class BackupMemoryTests
{
    /// <summary>What is really in use, at every tenth of the way.</summary>
    sealed class Peak(long start) : IProgress<double>
    {
        /// <summary>It can stay at zero: what earlier tests have left goes meanwhile, and then less is in use than at the start.</summary>
        public long Above { get; private set; }
        public int Looks { get; private set; }
        public void Report(double value)
        {
            if ((int)(value * 100) % 10 != 0) return;
            Above = Math.Max(Above, GC.GetTotalMemory(true) - start);
            Looks++;
        }
    }

    /// <summary>The pictures of a history do not fit in memory together: neither while a backup is written, checked and restored, nor on the
    /// way to a device that is slow to take them.</summary>
    [Fact]
    public void ManyLargePictures_AreNeverInMemoryTogether()
    {
        const int count = 30, size = 5_000_000; // 150 MB
        const long most = 50_000_000;
        var cancel = TestContext.Current.CancellationToken;
        using var a = new TestPeer("Pictures", app: "1.7.0");
        for (var i = 0; i < count; i++) a.Node.SetPinned(a.Node.SendImage(NcCrypto.Random(size), "image/png")!.Id, true);
        Until(() => a.Node.BackupContents().Pinned == count, "pinned");
        using var b = new TestPeer("Restored", app: "1.7.0");
        using var peer = new ScriptedMember(b, features: true, app: "1.7.0"); // reads nothing for now
        Until(() => b.Node.Snapshot().Online.Contains(peer.Id), "connected");
        var path = Path.Combine(a.Dir, "pictures.nearclip");
        var peak = new Peak(GC.GetTotalMemory(true));
        using (var file = File.Create(path)) a.Node.WriteBackup(file, "password", progress: peak, cancel: cancel);
        Assert.InRange(new FileInfo(path).Length, (long)count * size, (long)count * size + 1_000_000);
        using (var backup = NearclipNode.ReadBackup(File.OpenRead(path), "password", peak, cancel))
            Assert.Equal(count, b.Node.RestoreBackup(backup, peak, cancel).Added);
        Assert.NotEqual(0, peak.Looks);
        Assert.InRange(peak.Above, 0, most);
        Assert.InRange(b.Node.QueuedFor(peer.Id), 1, NearclipNode.BacklogBytes + 2 * size);
        // The other device gets all of them in the end.
        for (var i = 0; i < count; i++) peer.Next("clip", 60);
        Assert.InRange(b.Node.QueuedFor(peer.Id), 0, NearclipNode.BacklogBytes + 2 * size);
    }
}
