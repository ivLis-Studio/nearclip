using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>Files that arrive by themselves (PROTOCOL.md §14.6) and copied files under a rule (§14.5). The sender is driven by hand, so
/// that the network can change at a certain point of a transfer.</summary>
public sealed class ReceptionTests : IDisposable
{
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name)
    {
        var p = new TestPeer(name, app: "1.7.0");
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    /// <summary>A file another device offers.</summary>
    sealed record Offer(string Id, byte[] Data, string? Batch = null, int Count = 0, long Total = 0, string Name = "Report.bin")
    {
        public static Offer Of(int size, string name = "Report.bin") => new(Ids.New(), NcCrypto.Random(size), Name: name);

        public void SendTo(ScriptedMember sender) => sender.Send(WireJson.Object(w =>
        {
            w.WriteString("t", "file_offer"); w.WriteString("id", Id); w.WriteString("name", Name);
            w.WriteNumber("size", Data.Length); w.WriteString("sha", Hex.Encode(NcCrypto.Sha256(Data)));
            if (Batch is null) return;
            w.WriteStartObject("clip");
            w.WriteString("batch", Batch); w.WriteNumber("count", Count); w.WriteNumber("total", Total); w.WriteNumber("ageMs", 0);
            w.WriteEndObject();
        }));

        public void SendChunk(ScriptedMember sender, int index) =>
            sender.SendChunk(Id, (byte)index, Data[(index * Wire.ChunkSize)..Math.Min(Data.Length, (index + 1) * Wire.ChunkSize)]);
    }

    /// <summary>The messages about this file until the node has handled everything: what it asks for, and what it answers.</summary>
    static List<string> About(ScriptedMember sender, string id) => sender.Sync().Where(m => WireJson.Str(m, "id") == id).Select(m => WireJson.Str(m, "t") switch
    {
        "file_pull" => "pull " + WireJson.Long(m, "index"),
        "file_status" => WireJson.Str(m, "status")!,
        var type => type!,
    }).ToList();

    static (string Status, string? Wait, long Bytes) State(TestPeer p, string id) =>
        p.Node.FileTransfers().Single(f => f.Id == id) is var f ? (f.Status, f.WaitReason, f.Bytes) : default;

    [Fact]
    public void Limits_DecideByTheSizeAndTheConnection()
    {
        var a = Peer("Receiver");
        using var sender = new ScriptedMember(a, features: true);
        sender.Next("inv");
        List<string> Send(Offer offer)
        {
            offer.SendTo(sender);
            return About(sender, offer.Id);
        }
        a.Node.SetAutoReceive(2_000_000, 500_000);
        // On a hotspot, but the sender is in the same network: that uses no mobile data.
        a.Node.SetMetered(true);
        Assert.Equal(["pull 0"], Send(Offer.Of(1_500_000)));
        a.Node.SetMetered(true, everySession: true);
        var (tiny, first, second, large) = (Offer.Of(400_000), Offer.Of(1_200_000), Offer.Of(1_300_000), Offer.Of(3_000_000));
        Assert.Equal(["pull 0"], Send(tiny));
        foreach (var offer in new[] { first, second, large }) Assert.Empty(Send(offer));
        Assert.Equal([("offered", "wifi", 0L), ("offered", "wifi", 0L), ("offered", null, 0L)], new[] { first, second, large }.Select(o => State(a, o.Id)));
        // The user does not want to wait for one of them. It goes on over mobile data, whatever changes.
        Assert.True(a.Node.AcceptFile(first.Id));
        Assert.Equal(["pull 0"], About(sender, first.Id));
        Assert.False(a.Node.AcceptFile(first.Id));
        a.Node.SetAutoReceive(2_000_000, 0);
        Assert.Empty(About(sender, first.Id));
        Assert.Equal(("active", null, 0L), State(a, first.Id));
        // The other one comes by itself on Wi-Fi, the large one with a higher limit.
        a.Node.SetMetered(false);
        Assert.Equal(["pull 0"], About(sender, second.Id));
        Assert.Equal(("offered", null, 0L), State(a, large.Id));
        a.Node.SetAutoReceive(null, 0);
        Assert.Equal(["pull 0"], About(sender, large.Id));
        // Nothing comes by itself.
        a.Node.SetAutoReceive(0, 0);
        var (nothing, asked) = (Offer.Of(0), Offer.Of(5));
        Assert.Empty(Send(nothing));
        Assert.Empty(Send(asked));
        Assert.Equal(("offered", null, 0L), State(a, nothing.Id));
        a.Node.CancelFile(asked.Id);
        Assert.Equal(["declined"], About(sender, asked.Id));
        a.Node.SetAutoReceive(null, null);
        Assert.Empty(About(sender, asked.Id));
        Until(() => State(a, nothing.Id).Status == "completed", "the empty file");
    }

    [Fact]
    public void AFileOnItsWay_StopsOnMobileData_AndGoesOnWhereItWas()
    {
        var a = Peer("Traveller");
        a.Node.SetAutoReceive(null, 2_000_000);
        var sender = new ScriptedMember(a, features: true);
        sender.Next("inv");
        var file = Offer.Of(6 * Wire.ChunkSize + 100);
        file.SendTo(sender);
        Assert.Equal(["pull 0"], About(sender, file.Id));
        file.SendChunk(sender, 0);
        file.SendChunk(sender, 1);
        Assert.Empty(About(sender, file.Id));
        a.Node.SetMetered(true, everySession: true);
        Assert.Equal(["file_pause"], About(sender, file.Id));
        // What was asked for before still arrives. It does not count, or the file would go on.
        file.SendChunk(sender, 2);
        file.SendChunk(sender, 3);
        Assert.Empty(About(sender, file.Id));
        Assert.Equal(("active", "wifi", 2L * Wire.ChunkSize), State(a, file.Id));

        // The same after the sender was away, and after this device was.
        var id = sender.Id;
        sender.Dispose();
        a.Wait<NodeEvent.PeerDown>("gone", e => e.Id == id);
        Assert.Equal(("active", null, 2L * Wire.ChunkSize), State(a, file.Id));
        a.Restart();
        a.Node.SetAutoReceive(null, 2_000_000);
        a.Node.SetMetered(true, everySession: true);
        sender = new ScriptedMember(a, features: true, id);
        sender.Next("inv");
        file.SendTo(sender);
        Assert.Equal(["file_pause"], About(sender, file.Id));
        a.Node.SetMetered(false, everySession: true);
        Assert.Equal(["pull 2"], About(sender, file.Id));
        foreach (var index in new[] { 2, 3, 4 }) file.SendChunk(sender, index);
        Assert.Empty(About(sender, file.Id));
        // What is missing now fits the limit for mobile data.
        a.Node.SetMetered(true, everySession: true);
        Assert.Empty(About(sender, file.Id));
        file.SendChunk(sender, 5);
        Assert.Equal(["pull 6"], About(sender, file.Id));
        file.SendChunk(sender, 6);
        Assert.Equal("completed", WireJson.Str(sender.Next("file_status"), "status"));
        Assert.Equal(file.Id, a.Wait<NodeEvent.FileReceived>("received").File.Id);
        using var received = new MemoryStream();
        a.Node.ExportReceivedFile(file.Id, received);
        Assert.Equal(file.Data, received.ToArray());
        sender.Dispose();
    }

    [Fact]
    public void ReceiveNow_GoesOnOverMobileData_AlsoAfterARestart()
    {
        var a = Peer("In a hurry");
        a.Node.SetAutoReceive(1_000_000, 0);
        var sender = new ScriptedMember(a, features: true);
        sender.Next("inv");
        // Too large to come by itself, so the user took it, on Wi-Fi. That does not say anything about mobile data.
        var file = Offer.Of(3 * Wire.ChunkSize);
        file.SendTo(sender);
        Assert.Empty(About(sender, file.Id));
        Assert.True(a.Node.AcceptFile(file.Id));
        Assert.Equal(["pull 0"], About(sender, file.Id));
        file.SendChunk(sender, 0);
        sender.Sync();
        a.Node.SetMetered(true, everySession: true);
        Assert.Equal(["file_pause"], About(sender, file.Id));
        Assert.Equal("wifi", State(a, file.Id).Wait);
        Assert.True(a.Node.AcceptFile(file.Id));
        Assert.Equal(["pull 1"], About(sender, file.Id));
        var id = sender.Id;
        sender.Dispose();
        a.Restart();
        a.Node.SetAutoReceive(1_000_000, 0);
        a.Node.SetMetered(true, everySession: true);
        using var again = new ScriptedMember(a, features: true, id);
        again.Next("inv");
        file.SendTo(again);
        Assert.Equal(["pull 1"], About(again, file.Id));
    }

    [Fact]
    public void ACopiedBatch_WaitsAsAWhole_AndIsNoLargerThanItSays()
    {
        var a = Peer("Batches");
        a.Node.SetAutoReceive(1_000_000, 500_000);
        a.Node.SetMetered(true, everySession: true);
        using var sender = new ScriptedMember(a, features: true);
        sender.Next("inv");
        var batch = Ids.New();
        List<Offer> Batch(string id, int count, long total, params int[] sizes) => sizes.Select(size => new Offer(Ids.New(), NcCrypto.Random(size), id, count, total)).ToList();
        var files = Batch(batch, 3, 900_000, 300_000, 300_000, 300_000);
        foreach (var file in files.Take(2)) file.SendTo(sender);
        Assert.Empty(About(sender, files[0].Id));
        Assert.All(files.Take(2), f => Assert.Equal(("offered", "wifi", 0L), State(a, f.Id)));
        // "Receive now" is for all of it, also for what comes later.
        Assert.Equal(2, a.Node.AcceptBatch(batch).Count(x => x.Accepted));
        files[2].SendTo(sender);
        var pulls = sender.Sync().Where(m => WireJson.Str(m, "t") == "file_pull").Select(m => WireJson.Str(m, "id"));
        Assert.Equal(files.Select(f => f.Id), pulls);
        foreach (var file in files) file.SendChunk(sender, 0);
        Assert.Equal(batch, a.Wait<NodeEvent.BatchCompleted>("batch").Batch);
        Assert.False(a.Saw<NodeEvent.FileReceived>());

        // More bytes, or more files, than the batch says.
        a.Node.SetMetered(false);
        foreach (var (count, total) in new[] { (3, 500_000L), (1, 900_000L) })
        {
            var lying = Batch(Ids.New(), count, total, 300_000, 300_000);
            foreach (var file in lying) file.SendTo(sender);
            Assert.Equal(["declined"], About(sender, lying[1].Id));
        }
        // Or than its first offer said: 5 of 10 bytes were taken, and the next file says that it is part of 200 MB.
        var small = Batch(Ids.New(), 2, 10, 5).Single();
        small.SendTo(sender);
        foreach (var (count, total) in new[] { (20, 200_000_000L), (2, 200_000_000L), (20, 10L), (2, 7L) })
        {
            var grown = new Offer(Ids.New(), NcCrypto.Random(5), small.Batch, count, total);
            grown.SendTo(sender);
            Assert.Equal(["declined"], About(sender, grown.Id));
        }
        var second = new Offer(Ids.New(), NcCrypto.Random(5), small.Batch, 2, 10);
        second.SendTo(sender);
        Assert.Equal(["pull 0"], About(sender, second.Id));
        // With the setting off it is up to the user, Wi-Fi or not.
        a.Node.SetAutoReceiveCopiedFiles(false);
        a.Node.SetMetered(true, everySession: true);
        var asked = Batch(Ids.New(), 1, 600_000, 600_000).Single();
        asked.SendTo(sender);
        Assert.Empty(About(sender, asked.Id));
        Assert.Equal(("offered", null, 0L), State(a, asked.Id));
        a.Node.SetMetered(false);
        a.Node.SetAutoReceiveCopiedFiles(true);
        Assert.Equal(["pull 0"], About(sender, asked.Id));
    }

    [Fact]
    public void CopiedFiles_KeepToTheRule_FilesSentByHandDoNot()
    {
        var a = Peer("Rule");
        using var sender = new ScriptedMember(a, features: true, app: "1.6.0");
        using var other = new ScriptedMember(a, features: true, app: "1.7.0");
        sender.Next("inv");
        other.Next("inv");
        a.Node.SetRule(a.Id, new DeviceRule([RuleKind.Text]));
        var copied = new Offer(Ids.New(), NcCrypto.Random(100), Ids.New(), 1, 100);
        copied.SendTo(sender);
        Assert.Equal(["declined"], About(sender, copied.Id));
        Assert.Empty(a.Node.FileTransfers());
        var sent = Offer.Of(100);
        sent.SendTo(sender);
        Assert.Equal(["pull 0"], About(sender, sent.Id));

        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "copied here");
            var both = a.Node.OfferCopiedFiles([(path, "one.txt")])!;
            Assert.Equal(2, both.Ids.Count);
            a.Node.SetRule(other.Id, new DeviceRule([RuleKind.Text]));
            Assert.Single(a.Node.OfferCopiedFiles([(path, "two.txt")])!.Ids);
            // By hand it still goes there.
            var id = a.Node.QueueFile(path, other.Id);
            Assert.Contains(id, other.Sync().Where(m => WireJson.Str(m, "t") == "file_offer").Select(m => WireJson.Str(m, "id")));
            // What was offered before the rule is taken back when the device is there again.
            var first = a.Node.FileTransfers().Single(f => f.Batch == both.Batch && f.Peer == other.Id);
            other.Dispose();
            a.Wait<NodeEvent.PeerDown>("gone", e => e.Id == other.Id);
            using var again = new ScriptedMember(a, features: true, other.Id, "1.7.0");
            var messages = again.Sync();
            Assert.Equal([id], messages.Where(m => WireJson.Str(m, "t") == "file_offer").Select(m => WireJson.Str(m, "id")));
            Assert.Equal("cancelled", a.Node.FileTransfers().Single(f => f.Id == first.Id).Status);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ASavedFile_LeavesNearclip_AndSaysWhereItIs()
    {
        var a = Peer("Saver");
        using (var sender = new ScriptedMember(a, features: true))
        {
            sender.Next("inv");
            var file = Offer.Of(1000);
            Assert.False(a.Node.MarkFileSaved(file.Id, "/nowhere"));
            file.SendTo(sender);
            sender.Sync();
            Assert.False(a.Node.MarkFileSaved(file.Id, "/not/yet"));
            file.SendChunk(sender, 0);
            a.Wait<NodeEvent.FileReceived>("received");
            Assert.Equal(1, a.Node.Usage().Files);
            Assert.True(a.Node.MarkFileSaved(file.Id, "/Downloads/Report.bin"));
            Assert.False(a.Node.MarkFileSaved(file.Id, "/twice"));
            var saved = Assert.Single(a.Node.FileTransfers());
            Assert.Equal(("/Downloads/Report.bin", "completed", false, false), (saved.SavedTo, saved.Status, saved.InLibrary, saved.Hidden));
            Assert.Equal(0, a.Node.Usage().Files);
            Assert.Throws<FileNotFoundException>(() => a.Node.ExportReceivedFile(file.Id, new MemoryStream()));
            Assert.DoesNotContain(Directory.GetFiles(Path.Combine(a.Dir, "transfers")), f => f.Contains(file.Id));
            // The sender asks again: it is still received.
            file.SendTo(sender);
            Assert.Contains("completed", About(sender, file.Id));
        }
        a.Restart();
        Assert.Equal("/Downloads/Report.bin", Assert.Single(a.Node.FileTransfers()).SavedTo);
    }

    /// <summary>What goes to several devices, by hand or as a copied batch, is stored once, and only until the last one is done with it.</summary>
    [Fact]
    public void AFileForSeveralDevices_IsStoredOnce_AndNotLongerThanNeeded()
    {
        var a = Peer("Sender");
        using var first = new ScriptedMember(a, features: true);
        using var second = new ScriptedMember(a, features: true);
        using var older = new ScriptedMember(a, features: false); // takes no files
        foreach (var member in new[] { first, second, older }) member.Next("inv");
        string[] Stored() => Directory.GetFiles(Path.Combine(a.Dir, "transfers"), "*.sealed");
        string Offered(ScriptedMember member) => WireJson.Str(Assert.Single(member.Sync(), m => WireJson.Str(m, "t") == "file_offer"), "id")!;
        void Answer(ScriptedMember member, string id, string status)
        {
            member.Send(WireJson.Object(w => { w.WriteString("t", "file_status"); w.WriteString("id", id); w.WriteString("status", status); }));
            member.Sync();
            Assert.Equal(status, State(a, id).Status);
        }

        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "for everyone");
            var sent = a.Node.QueueFile(path, [first.Id, older.Id, a.Id, Ids.New(), second.Id], "all.txt");
            Assert.Equal(sent, [Offered(first), Offered(second)]);
            Assert.Single(Stored());
            Answer(first, sent[0], "completed");
            Assert.Single(Stored());
            Answer(second, sent[1], "declined");
            Assert.Empty(Stored());
            Assert.Equal(2, a.Node.OfferCopiedFiles([(path, "copied.txt")])!.Ids.Count);
            Assert.Single(Stored());
            foreach (var member in new[] { first, second }) Answer(member, Offered(member), "completed");
            Assert.Empty(Stored());

            Assert.Throws<InvalidOperationException>(() => a.Node.QueueFile(path, [older.Id, a.Id]));
            Assert.Throws<InvalidOperationException>(() => a.Node.QueueFile(path, []));
            Assert.Empty(Stored());
            // One that failed can be sent again, so it stays. What nobody needs goes when Nearclip starts.
            Answer(first, a.Node.QueueFile(path, first.Id), "failed");
            var needed = Assert.Single(Stored());
            foreach (var unused in new[] { ".sealed", ".data", ".part" }) File.WriteAllText(Path.Combine(a.Dir, "transfers", Ids.New() + unused), "old");
            a.Restart();
            Until(() => Directory.GetFiles(Path.Combine(a.Dir, "transfers")).Length == 2, "cleaned up"); // the file and the journal
            Assert.Equal([needed], Stored());
        }
        finally { File.Delete(path); }
    }

    /// <summary>DESIGN.md §9.13: a free name, whole files only, and nothing lost when it does not work.</summary>
    [Fact]
    public void SavingToAFolder_TakesAFreeName_AndKeepsTheFileWhenItFails()
    {
        var a = Peer("Folder");
        using var sender = new ScriptedMember(a, features: true);
        sender.Next("inv");
        Offer Received(int size, string name = "Report.bin")
        {
            var file = Offer.Of(size, name);
            file.SendTo(sender);
            for (var i = 0; i * Wire.ChunkSize < size; i++) file.SendChunk(sender, i);
            sender.Sync();
            Until(() => State(a, file.Id).Status == "completed", "received");
            return file;
        }
        List<string> InLibrary() => a.Node.FileTransfers().Where(f => f.InLibrary).Select(f => f.Id).ToList();
        var folder = Directory.CreateTempSubdirectory("nearclip-received-").FullName;
        try
        {
            var (first, second, third) = (Received(10), Received(1_200_000), Received(0, "Report.bin:hidden"));
            Assert.Equal(Path.Combine(folder, "Report.bin"), a.Node.SaveReceivedFile(first.Id, folder));
            Directory.CreateDirectory(Path.Combine(folder, "Report (2).bin"));
            Assert.Equal(Path.Combine(folder, "Report (3).bin"), a.Node.SaveReceivedFile(second.Id, folder));
            Assert.Equal(Path.Combine(folder, "Report.bin_hidden"), a.Node.SaveReceivedFile(third.Id, folder)); // no stream of the first one
            Assert.Equal(second.Data, File.ReadAllBytes(Path.Combine(folder, "Report (3).bin")));
            Assert.Equal(first.Data, File.ReadAllBytes(Path.Combine(folder, "Report.bin")));
            Assert.Empty(InLibrary());
            Assert.Equal(Path.Combine(folder, "Report (3).bin"), a.Node.FileTransfers().Single(f => f.Id == second.Id).SavedTo);
            Assert.Throws<FileNotFoundException>(() => a.Node.SaveReceivedFile(second.Id, folder));
            Assert.Throws<FileNotFoundException>(() => a.Node.SaveReceivedFile(Ids.New(), folder));
            Assert.Equal(4, Directory.GetFileSystemEntries(folder).Length);

            // The folder is gone. Then it is there, and the file cannot be read to its end.
            var fourth = Received(2_500_000);
            Assert.Equal((true, false), (NearclipNode.CanSaveTo(folder), NearclipNode.CanSaveTo(Path.Combine(folder, "gone"))));
            Assert.Equal(4, Directory.GetFileSystemEntries(folder).Length);
            Assert.ThrowsAny<IOException>(() => a.Node.SaveReceivedFile(fourth.Id, Path.Combine(folder, "gone")));
            Assert.Equal([fourth.Id], InLibrary());
            var stored = Path.Combine(a.Dir, "transfers", fourth.Id + ".sealed");
            var bytes = File.ReadAllBytes(stored);
            bytes[^1] ^= 1;
            File.WriteAllBytes(stored, bytes);
            Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => a.Node.SaveReceivedFile(fourth.Id, folder));
            Assert.Equal(4, Directory.GetFileSystemEntries(folder).Length);
            Assert.Equal([fourth.Id], InLibrary());
            Assert.Null(a.Node.FileTransfers().Single(f => f.Id == fourth.Id).SavedTo);
            // What an earlier attempt left behind goes, but not what another one is writing right now.
            string stale = Path.Combine(folder, "a.nearclip-part"), fresh = Path.Combine(folder, "b.nearclip-part");
            foreach (var part in new[] { stale, fresh }) File.WriteAllText(part, "half");
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));
            bytes[^1] ^= 1;
            File.WriteAllBytes(stored, bytes);
            Assert.Equal(fourth.Data, File.ReadAllBytes(a.Node.SaveReceivedFile(fourth.Id, folder)));
            Assert.Equal((false, true), (File.Exists(stale), File.Exists(fresh)));
        }
        finally { Directory.Delete(folder, true); }
    }
}
