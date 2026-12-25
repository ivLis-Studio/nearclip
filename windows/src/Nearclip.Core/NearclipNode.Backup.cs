using System.Security.Cryptography;

namespace Nearclip.Core;

/// <summary>History and pinned items in one file, locked with a password (PROTOCOL.md §14.7).</summary>
public sealed partial class NearclipNode
{
    // ================================================================ writing

    /// <summary>What a backup made now would hold.</summary>
    public BackupSummary BackupContents(bool includeImages = true) => Q.Invoke(() => Summarize(BackupClips(includeImages)));

    /// <summary>Everything in the history except codes, sensitive text and what is too large to be a clip. Of several copies of the same
    /// content it is the pinned one, else the newest.</summary>
    List<StoredClip> BackupClips(bool includeImages) => _store.History
        .Where(c => !c.LocalOnly && c.Clip.IsPinnable && (!c.Clip.IsImage || (includeImages && _store.HasBlob(c.Id))))
        .GroupBy(c => (c.Clip.Kind, c.Clip.IsImage ? c.Clip.Sha : c.Clip.Text))
        .Select(copies => copies.FirstOrDefault(c => c.Pinned) ?? copies.First()).ToList();

    static BackupSummary Summarize(IReadOnlyCollection<StoredClip> clips) => new(clips.Count, clips.Count(c => c.Pinned), clips.Count(c => c.Clip.IsImage),
        clips.Sum(c => c.Clip.IsImage ? c.Clip.Size ?? 0 : 0));

    /// <summary>Writes a backup on the caller's thread, one picture in memory at a time. What is copied or deleted meanwhile is not in it.
    /// Returns what was written.</summary>
    public BackupSummary WriteBackup(Stream output, string password, bool includeImages = true, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var (clips, created) = Q.Invoke(() => (BackupClips(includeImages).Select(WithSourceName).ToList(), Now()));
        var planned = Summarize(clips);
        var percent = new Percent(progress);
        using var writer = new BackupWriter(output, password);
        writer.WriteJson(WireJson.Object(w =>
        {
            w.WriteString("t", "backup");
            w.WriteNumber("v", 1);
            w.WriteNumber("created", created);
            if (_o.AppVersion is { } version) w.WriteString("app", version);
            w.WriteString("platform", Platform);
            w.WriteNumber("clips", planned.Clips);
            w.WriteNumber("pinned", planned.Pinned);
            w.WriteNumber("images", planned.Images);
        }));
        var written = new List<StoredClip>();
        // A clip without a picture counts like a small one, so that a long history of texts moves as well.
        long total = planned.ImageBytes + planned.Clips * 1024L, done = 0;
        foreach (var sc in clips)
        {
            cancel.ThrowIfCancellationRequested();
            percent.At((double)done / total);
            done += 1024 + (sc.Clip.IsImage ? sc.Clip.Size ?? 0 : 0);
            // One picture that is gone or broken must not spoil the file.
            var picture = sc.Clip.IsImage ? IntactPicture(sc) : null;
            if (sc.Clip.IsImage && picture is null) continue;
            if (!writer.WriteJson(BackupEntry(sc)) && !(sc.Clip.HasFormats && writer.WriteJson(BackupEntry(sc with { Clip = sc.Clip with { Html = null, Rtf = null } })))) continue;
            if (picture is not null) writer.WritePicture(sc.Id, picture);
            written.Add(sc);
        }
        writer.WriteJson(WireJson.Object(w => { w.WriteString("t", "end"); w.WriteNumber("clips", written.Count); }));
        percent.At(1);
        return Summarize(written) with { Created = created, App = _o.AppVersion, Platform = Platform };
    }

    /// <summary>Writes a backup to a file of the user. An older one with the same name stays until the new one is complete.</summary>
    public BackupSummary SaveBackup(string path, string password, bool includeImages = true, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var written = new BackupSummary(0, 0, 0, 0);
        WholeFile.Replace(path, output => written = WriteBackup(output, password, includeImages, progress, cancel));
        return written;
    }

    /// <summary>With the name the device it was copied on has now.</summary>
    StoredClip WithSourceName(StoredClip sc) =>
        _store.Members.GetValueOrDefault(sc.Clip.Src) is { Name.Length: > 0 } source ? sc with { SrcName = source.Name, SrcPlatform = source.Platform } : sc;

    byte[]? IntactPicture(StoredClip sc) =>
        _store.ReadBlob(sc.Id) is { } picture && picture.Length == sc.Clip.Size && Hex.Encode(SHA256.HashData(picture)) == sc.Clip.Sha ? picture : null;

    static byte[] BackupEntry(StoredClip sc) => WireJson.Object(w =>
    {
        w.WriteString("t", "clip");
        w.WritePropertyName("clip");
        WireJson.WriteClip(w, sc.Clip with { HistoryFor = null, Recipients = null, Receipt = null });
        w.WriteNumber("at", sc.OrderingTs);
        WireJson.WriteState(w, sc.State);
        if (sc.Title is not null) w.WriteString("title", sc.Title);
        if (sc.ImageText is not null) w.WriteString("imageText", sc.ImageText);
        if (sc.SrcName is not null) w.WriteString("srcName", sc.SrcName);
        if (sc.SrcPlatform is not null) w.WriteString("srcPlatform", sc.SrcPlatform);
    });

    // ================================================================ reading and restoring

    /// <summary>Whether this is a backup that this version can read, before anyone is asked for the password. Throws
    /// <see cref="BackupException"/> when it is not.</summary>
    public static void CheckBackup(Stream file) => BackupFile.ReadHeader(file);

    /// <summary>Checks a backup from its first to its last byte. Takes the stream over, which has to be seekable. Throws
    /// <see cref="BackupException"/> when the backup cannot be used.</summary>
    public static BackupFile ReadBackup(Stream file, string password, IProgress<double>? progress = null, CancellationToken cancel = default) =>
        new(file, password, progress, cancel);

    /// <summary>Puts the items of a checked backup into the history, one picture in memory at a time. Restored items stay on this device,
    /// except for pinned ones. <see cref="NodeEvent.Restored"/> follows.</summary>
    public RestoreResult RestoreBackup(BackupFile backup, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var result = new RestoreResult(0, 0, 0);
        try
        {
            foreach (var item in backup.Read(pictures: true, null, progress, cancel))
                result = Q.Invoke(() => RestoreItem(item)) switch
                {
                    true => result with { Added = result.Added + 1 },
                    false => result with { Known = result.Known + 1 },
                    null => result with { Skipped = result.Skipped + 1 },
                };
            return result;
        }
        finally { Emit(new NodeEvent.Restored(result)); }
    }

    /// <summary>True: added. False: the history has it, and a pinned one is pinned there. Null: not restored.</summary>
    bool? RestoreItem(BackupItem item)
    {
        var clip = item.Clip;
        if (!clip.IsPinnable || !item.IsUsable) return null;
        var pinned = item.State.Pin is { Pinned: true };
        if ((_store.Get(clip.Id) ?? _store.History.FirstOrDefault(c => c.Clip.IsPinnable && HasSameContent(c.Clip, clip))) is { } here)
        {
            if (!pinned || !here.Clip.IsPinnable) return false;
            // With the pin it gets a folder when it is in none.
            if (!here.Pinned) ChangePin(here, true, here.Folder.Length > 0 ? null : item.State.Folder?.Name);
            // And keywords with their time when it never had any (§15.2).
            if (here.KeywordsTs == 0 && item.State.Keywords is ({ Length: > 0 } words, var ts) && ApplyKeywords(here.Id, words, Math.Min(ts, Now())) is { } found) KeywordsApplied([found], null);
            return false;
        }
        var now = Now();
        // Deleted on some device: restoring it is the newer wish, under an id nobody has deleted.
        var renewed = _store.State.Tombstones.ContainsKey(clip.Id);
        if (renewed) clip = clip with { Id = Ids.New() };
        var order = Math.Clamp(item.At, 0, now);
        var restored = new StoredClip(Address(clip with { Recipients = null, Receipt = null }, order), GroupId, false, order,
            item.SrcName is { } name ? GroupRules.OneLine(name, 64) : null, item.SrcPlatform is { } platform ? GroupRules.OneLine(platform, 16) : null, LocalOrder: order,
            ImageText: clip.IsImage && _readsImageText && item.ImageText is { } text ? NormalizeImageText(text) : null,
            Title: clip.IsText && GroupRules.IsLink(clip.Text!) && item.Title is { } title && LinkTitles.CleanTitle(title) is { Length: > 0 } line ? line : null,
            RestoredAt: now, Renewed: renewed);
        // An unpinned clip starts without a pin change: that is what keeps it here (StoredClip.StaysHere).
        KeepRestored(WithState(restored, item.State with { Pin = !pinned ? null : renewed ? (true, now) : item.State.Pin }), item.Picture);
        return true;
    }

    static bool HasSameContent(Clip a, Clip b) => a.Kind == b.Kind && (a.IsImage ? a.Sha == b.Sha : a.Text == b.Text);

    /// <summary>Stores a restored clip. A pinned one goes to the other devices like a new snippet.</summary>
    StoredClip KeepRestored(StoredClip sc, byte[]? picture)
    {
        _store.Add(sc, picture);
        if (!sc.StaysHere) Share(sc.Id);
        return sc;
    }

    /// <summary>A clip the other devices have not heard of yet goes to all of them, with its pin and folder.</summary>
    void Share(string id)
    {
        foreach (var s in _online.Values.ToList())
        {
            s.Backlog.Add(id);
            SendBacklog(s);
        }
    }

    /// <summary>A restored clip was deleted on a device before it was restored here, which this device had not heard of then. It goes on under
    /// a new id, as if the deletion had been known.</summary>
    void Renew(StoredClip sc)
    {
        var picture = sc.Clip.IsImage || sc.HasLinkPicture ? _store.ReadBlob(sc.Id) : null;
        if (sc.Clip.IsImage && picture is null) return;
        var now = Now();
        var clip = sc.Clip with { Id = Ids.New(), Recipients = null };
        var renewed = KeepRestored(sc with
        {
            Clip = Address(clip, sc.OrderingTs), PinTs = sc.PinTs > 0 ? now : 0, FolderTs = sc.FolderTs > 0 ? now : 0, KeywordsTs = sc.KeywordsTs > 0 ? now : 0, Renewed = true,
        }, picture);
        Emit(new NodeEvent.ClipAdded(renewed, false, false, true));
    }
}
