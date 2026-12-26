using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>A file transfer (PROTOCOL.md §6.8). <see cref="Batch"/>, <see cref="BatchCount"/>, <see cref="BatchTotal"/> and
/// <see cref="CopiedAt"/> (this device's clock) describe the copied batch it belongs to (§12.7), if any.
/// <see cref="WaitReason"/> says why nothing moves: <c>policy</c>, <c>peer_policy</c>, <c>wifi</c> (§14.6) or <c>stalled</c>.
/// <see cref="SavedTo"/> is where a received file went that Nearclip does not keep itself, and <see cref="OverMobile"/> that the user
/// took it although it uses mobile data.</summary>
public sealed record FileTransfer(string Id, string Peer, string Group, string Name, long Size, string Sha,
    bool Outgoing, long Created, string Status, long Bytes = 0,
    bool Hidden = false, bool SavedLocally = true, string? PayloadId = null, string? WaitReason = null,
    string? Batch = null, int BatchCount = 0, long BatchTotal = 0, long CopiedAt = 0, string? SavedTo = null, bool OverMobile = false)
{
    internal string StorageId => PayloadId ?? Id;
    public bool InLibrary => !Outgoing && Status == "completed" && SavedLocally && Bytes >= 0;
    public bool Terminal => Status is "completed" or "declined" or "cancelled" or "failed";
    /// <summary>What Nearclip stores of it is still read or written. A file that was not sent can be tried again.</summary>
    internal bool NeedsStorage => InLibrary || !Terminal || (Outgoing && Status == "failed");
}

public sealed partial class NearclipNode
{
    /// <summary>A copied image up to this size goes as a clip, also during catch-up (PROTOCOL.md §7). A larger one is sent as a
    /// file.</summary>
    public const int AutomaticTransferLimit = 30_000_000;
    const long FileSizeLimit = (1L << 32) * Wire.ChunkSize;
    const int FileJournalCapacity = 200;
    const int RetainedReceipts = 800;
    readonly Dictionary<string, FileTransfer> _files = new(StringComparer.Ordinal);
    readonly Dictionary<string, PeerSession> _fileVerification = new(StringComparer.Ordinal);
    string FilesDirectory => Path.Combine(_o.StateDirectory, "transfers");
    string FileJournal => Path.Combine(FilesDirectory, "index.json");
    sealed record FilePull(PeerSession Session, long Received, long End, DateTime Updated, int Retry = 0, bool Waiting = false);
    readonly Dictionary<string, FilePull> _filePulls = new(StringComparer.Ordinal);
    readonly Dictionary<string, PeerSession> _remotePausedFiles = new(StringComparer.Ordinal);
    TransferPayload _payloads = null!;
    LocalVault? _fileVault;
    bool _autoReceiveCopiedFiles = true;
    /// <summary>The largest sizes taken without asking (PROTOCOL.md §14.6), null for any.</summary>
    long? _wifiLimit = 30_000_000, _mobileLimit = 10_000_000;
    bool _metered, _everySessionMetered;
    readonly HashSet<string> _reportedBatches = new(StringComparer.Ordinal);

    void LoadTransfers()
    {
        Directory.CreateDirectory(FilesDirectory);
        _fileVault = new LocalVault(_o.SecretStore);
        _payloads = new TransferPayload(FilesDirectory, _fileVault.TransferKey());
        if (!File.Exists(FileJournal)) return;
        foreach (var item in JsonSerializer.Deserialize<FileTransfer[]>(_fileVault.Read(FileJournal)) ?? [])
            if (Guid.TryParseExact(item.Id, "D", out _) && Guid.TryParseExact(item.StorageId, "D", out _) &&
                item.Size >= 0 && item.Size <= FileSizeLimit) _files[item.Id] = item;
        var needed = _files.Values.Where(i => i.NeedsStorage).ToArray();
        // Before 1.7 a file that went to several devices was kept for good. Listed now, before anything new is stored.
        var unused = _payloads.Others(needed.Select(i => i.StorageId).ToHashSet());
        _ = Task.Run(() =>
        {
            foreach (var path in unused) TransferPayload.DeletePath(path);
            foreach (var item in needed)
                try { _payloads.Migrate(item); }
                catch (Exception e) when (IsFileError(e)) { }
        });
    }

    public bool? SupportsFiles(string peer) => Q.Invoke(() => _online.GetValueOrDefault(peer)?.SupportsFiles);

    public IReadOnlyList<FileTransfer> FileTransfers() => Q.Invoke(() => _files.Values
        .Where(i => i.InLibrary || (i.Group == GroupId && i.Bytes >= 0 && !i.Hidden))
        .OrderByDescending(i => i.Created).Select(i => i.Group != GroupId ? i with { Hidden = true } : i with { WaitReason = WaitReasonOf(i) }).ToArray());

    string? WaitReasonOf(FileTransfer i)
    {
        if (i.Status == "active" || (i.Outgoing && i.Status == "waiting"))
        {
            var policy = FilePolicy(i.Peer);
            if (i.Outgoing ? !policy.Send : !policy.Receive) return "policy";
            if (_remotePausedFiles.ContainsKey(i.Id)) return "peer_policy";
        }
        if (WaitsForWifi(i)) return "wifi";
        return _filePulls.GetValueOrDefault(i.Id) is { } pull && (pull.Waiting || pull.Retry > 0) ? "stalled" : null;
    }

    /// <summary>The last path component in Unicode NFC (PROTOCOL.md §6.8), without control characters and the marks that reorder text: with one of
    /// those a program can look like a picture. Applied to names this device offers and to names it receives.</summary>
    internal static string SafeFileName(string raw)
    {
        var last = Utf8.Compose(raw).Replace('\\', '/').Split('/').Last();
        var kept = last.Where(ch => !char.IsControl(ch) && !GroupRules.IsHidden(ch)).Take(160).ToArray();
        var safe = new string(kept, 0, kept.Length > 0 && char.IsHighSurrogate(kept[^1]) ? kept.Length - 1 : kept.Length).Trim();
        return safe is "" or "." or ".." ? "File" : safe;
    }

    static bool IsFileError(Exception e) => e is IOException or UnauthorizedAccessException or CryptographicException;

    public string QueueFile(string path, string peer, string? name = null) => QueueFile(path, [peer], name)[0];

    /// <summary>Sends a file to several devices. Those that cannot take it are left out. Throws when none can.</summary>
    public IReadOnlyList<string> QueueFile(string path, IReadOnlyCollection<string> peers, string? name = null)
    {
        using var input = File.OpenRead(path);
        return QueueFile(input, name ?? Path.GetFileName(path), peers);
    }

    public string QueueFile(Stream input, string name, string peer) => QueueFile(input, name, [peer])[0];

    /// <summary>Stages the source once for every device, on the caller's I/O thread, so the original can be moved immediately
    /// afterwards.</summary>
    IReadOnlyList<string> QueueFile(Stream input, string name, IReadOnlyCollection<string> peers)
    {
        var group = Q.Invoke(() => { FileDestinations(peers); return GroupId; });
        var payload = Ids.New();
        try
        {
            var (size, sha) = _payloads.Stage(input, payload, FileSizeLimit);
            return Q.Invoke(() =>
            {
                if (GroupId != group) throw new InvalidOperationException("The paired group changed.");
                var items = FileDestinations(peers).Select(peer => OutgoingFile(peer, name, size, sha, payload)).ToArray();
                if (!StartTransfers(items)) throw new IOException("Could not save the transfer.");
                return items.Select(i => i.Id).ToArray();
            });
        }
        catch { _payloads.Delete(payload); throw; }
    }

    /// <summary>A copied image that is too large for a clip, sent as a file. Its location is removed like a clip's (PROTOCOL.md
    /// §13.5); other files are never changed.</summary>
    public string QueueImage(byte[] data, string name, string peer)
    {
        using var input = new MemoryStream(Q.Invoke(() => _removesPhotoLocation) ? ImageLocation.Remove(data) : data, writable: false);
        return QueueFile(input, name, peer);
    }

    SyncPolicy FilePolicy(string peer) => _store.State.Policies.GetValueOrDefault(peer) ?? new();

    /// <summary>The devices that can be sent a file. Throws when there is none.</summary>
    List<string> FileDestinations(IEnumerable<string> peers)
    {
        var able = peers.Where(peer => !_paused && peer != DeviceId && IsActive(peer) && FilePolicy(peer).Send &&
            _online.GetValueOrDefault(peer) is not { SupportsFiles: false }).ToList();
        if (able.Count == 0) throw new InvalidOperationException("File transfers are unavailable for this device.");
        if (!HasFileCapacity(able.Count)) throw new IOException("Transfer journal is full.");
        return able;
    }

    bool HasFileCapacity(int more = 1)
    {
        var expired = _files.Values.Where(i => (i.Bytes < 0 || i.Hidden) && !i.InLibrary).OrderByDescending(i => i.Created).Skip(RetainedReceipts).ToArray();
        foreach (var item in expired) _files.Remove(item.Id);
        if (expired.Length > 0 && !PersistFileTransfers())
            foreach (var item in expired) _files[item.Id] = item;
        return _files.Values.Count(i => i.Group == GroupId && !i.Terminal) + more <= FileJournalCapacity;
    }

    FileTransfer OutgoingFile(string peer, string name, long size, string sha, string payload) =>
        new(Ids.New(), peer, GroupId, SafeFileName(name), size, sha, true, Now(), "waiting", PayloadId: payload);

    /// <summary>Keeps transfers to other devices, all of them or none, and offers them.</summary>
    bool StartTransfers(IReadOnlyCollection<FileTransfer> items)
    {
        foreach (var item in items) _files[item.Id] = item;
        if (!PersistFileTransfers())
        {
            foreach (var item in items) _files.Remove(item.Id);
            return false;
        }
        Emit(new NodeEvent.FileTransfersChanged());
        foreach (var item in items)
            if (FileSession(item.Peer) is { } session) OfferFile(item, session);
        return true;
    }

    /// <summary>The user takes an offered file, or one that waits for Wi-Fi. Over mobile data it goes on there (PROTOCOL.md §14.6).</summary>
    public bool AcceptFile(string id) => Q.Invoke(() =>
    {
        if (!_files.TryGetValue(id, out var item) || item.Group != GroupId || item.Outgoing || (item.Status != "offered" && !WaitsForWifi(item)) ||
            !IsActive(item.Peer) || !FilePolicy(item.Peer).Receive || !CanStoreFile(item.Size - item.Bytes))
            return false;
        var session = FileSession(item.Peer);
        return TakeFile(item with { OverMobile = session is null ? _metered : UsesMobileData(session) }, session);
    });

    /// <summary>Starts or continues receiving a file.</summary>
    bool TakeFile(FileTransfer item, PeerSession? session)
    {
        var active = item with { Status = "active" };
        if (!SaveFileTransfer(active)) return false;
        if (session is not null && !WaitsForWifi(active)) RestartFilePull(active, session);
        return true;
    }

    public void CancelFile(string id) => Q.Invoke(() =>
    {
        if (!_files.TryGetValue(id, out var item) || item.Group != GroupId || item.Terminal) return;
        var updated = item with { Status = item.Status == "offered" ? "declined" : "cancelled" };
        if (!SaveFileTransfer(updated)) return;
        ClearFileWindow(id);
        DeleteTransferData(item);
        if (FileSession(item.Peer) is { } session) ReportFile(updated, session);
    });

    // ================================================================ files that arrive by themselves (§14.6)

    /// <summary>The largest file, or copied batch, this device takes without asking: on an ordinary connection and over mobile data
    /// (PROTOCOL.md §14.6). Null: any size, 0: none.</summary>
    public void SetAutoReceive(long? wifi, long? mobile) => Q.Post(() =>
    {
        (_wifiLimit, _mobileLimit) = (wifi, mobile);
        ReviewFiles();
    });

    /// <summary>Whether this device's default network is a hotspot or another metered one. That counts for remote sessions (§10): devices
    /// on the same network do not use it.</summary>
    /// <param name="everySession">Takes every session for one over mobile data (the CLI, which has no others).</param>
    public void SetMetered(bool on, bool everySession = false) => Q.Post(() =>
    {
        if ((_metered, _everySessionMetered) == (on, everySession)) return;
        (_metered, _everySessionMetered) = (on, everySession);
        ReviewFiles();
    });

    bool UsesMobileData(PeerSession session) => _metered && (_everySessionMetered || session.Route == PeerRoute.Remote);

    /// <summary>What to do with an incoming file on this connection, by what is missing of it or of the whole copied batch. A file that was
    /// taken already can only wait for a connection that is not metered.</summary>
    FileReception ReceptionOf(FileTransfer item, PeerSession session)
    {
        if (item.OverMobile) return FileReception.Accept;
        var taken = item.Status == "active";
        if (!taken && item.Batch is not null && !_autoReceiveCopiedFiles) return FileReception.Ask;
        return GroupRules.Reception(Missing(item), UsesMobileData(session), taken ? null : _wifiLimit, _mobileLimit);
    }

    long Missing(FileTransfer item) => item.Batch is { } batch ? item.BatchTotal - BatchFiles(item.Peer, batch).Sum(f => f.Bytes) : item.Size - item.Bytes;

    bool WaitsForWifi(FileTransfer item) => !item.Outgoing && item.Status is "offered" or "active" && FilePolicy(item.Peer).Receive &&
        FileSession(item.Peer) is { } session && ReceptionOf(item, session) == FileReception.Wifi;

    /// <summary>The limits or the network changed: takes what waited and may come now, stops what has to wait for Wi-Fi, and lets what was
    /// stopped go on.</summary>
    void ReviewFiles()
    {
        foreach (var item in _files.Values.Where(i => !i.Outgoing && i.Group == GroupId && i.Status is "offered" or "active").OrderBy(i => i.Created).ToArray())
            if (FilePolicy(item.Peer).Receive && FileSession(item.Peer) is { } session) ReviewFile(item, session);
        Emit(new NodeEvent.FileTransfersChanged());
    }

    void ReviewFile(FileTransfer item, PeerSession session)
    {
        var reception = ReceptionOf(item, session);
        if (item.Status == "offered")
        {
            if (reception == FileReception.Accept && CanStoreFile(Missing(item))) TakeFile(item, session);
        }
        else if (reception == FileReception.Wifi) PauseFile(item, session);
        else if (_filePulls.GetValueOrDefault(item.Id)?.Session != session && !_remotePausedFiles.ContainsKey(item.Id)) RestartFilePull(item, session);
    }

    /// <summary>Stops asking for a file and tells the sender. It goes on with the next request.</summary>
    void PauseFile(FileTransfer item, PeerSession session)
    {
        _filePulls.Remove(item.Id);
        if (session.SupportsFileWindow) session.SendJson(JsonSerializer.SerializeToUtf8Bytes(new { t = "file_pause", id = item.Id }));
    }

    // ================================================================ copied files (§12.7)

    /// <summary>"Receive copied files automatically" (default on for computers): batches within the limits of
    /// <see cref="SetAutoReceive"/> are taken without asking.</summary>
    public void SetAutoReceiveCopiedFiles(bool on) => Q.Post(() =>
    {
        _autoReceiveCopiedFiles = on;
        ReviewFiles();
    });

    /// <summary>Offers files copied on this device as one batch (PROTOCOL.md §12.7) to every connected member that takes
    /// copied files and passes the send policy. The caller zips folders first. Stages the files on the caller's thread.
    /// Returns null when the batch is too large (more than 20 files or 200,000,000 bytes) or cannot be read; the batch
    /// has no transfer ids when no device can take it. Copying files counts as a clipboard action either way.</summary>
    /// <param name="copiedAt">When the files were copied (this device's clock); now when null.</param>
    public CopiedBatch? OfferCopiedFiles(IReadOnlyList<(string Path, string Name)> files, long? copiedAt = null)
    {
        var copied = copiedAt ?? Q.Invoke(Now);
        var (group, peers) = Q.Invoke(() =>
        {
            if (copied > _newestLocalTs)
            {
                _newestLocalTs = copied;
                _store.State.ClipboardOrder = copied;
                _store.SaveSoon();
            }
            var targets = _paused ? [] : _online.Values
                .Where(s => s.SupportsFileClips && FilePeer(s) is { } peer && FilePolicy(peer).Send && RuleAllows(peer, RuleKind.File, copied))
                .Select(s => s.PeerId!).ToList();
            return (GroupId, targets);
        });
        if (files.Count is 0 or > Wire.MaxBatchFiles) return null;
        long total = 0;
        try { foreach (var (path, _) in files) total += new FileInfo(path).Length; }
        catch (Exception e) when (IsFileError(e)) { return null; }
        if (total > Wire.MaxBatchBytes) return null;
        var batch = Ids.New();
        if (peers.Count == 0) return new CopiedBatch(batch, []);
        // Each file is staged once and shared by the offers to every device.
        var staged = new List<(string Payload, string Name, long Size, string Sha)>();
        try
        {
            foreach (var (path, name) in files)
            {
                var payload = Ids.New();
                using var input = File.OpenRead(path);
                var (size, sha) = _payloads.Stage(input, payload, Wire.MaxBatchBytes);
                staged.Add((payload, name, size, sha));
            }
            if (staged.Sum(f => f.Size) > Wire.MaxBatchBytes) throw new IOException("The batch is too large.");
        }
        catch (Exception e) when (IsFileError(e))
        {
            foreach (var f in staged) _payloads.Delete(f.Payload);
            return null;
        }
        total = staged.Sum(f => f.Size);
        var result = Q.Invoke(() =>
        {
            if (GroupId != group || !HasFileCapacity(peers.Count * staged.Count)) return null;
            var now = Now();
            var items = peers.SelectMany(peer => staged.Select(f => OutgoingFile(peer, f.Name, f.Size, f.Sha, f.Payload) with
            {
                Created = now, Batch = batch, BatchCount = staged.Count, BatchTotal = total, CopiedAt = copied,
            })).ToArray();
            return StartTransfers(items) ? new CopiedBatch(batch, items.Select(i => i.Id).ToArray()) : null;
        });
        if (result is null) foreach (var f in staged) _payloads.Delete(f.Payload);
        return result;
    }

    /// <summary>Accepts every file of a copied batch that is offered or waits for Wi-Fi. Returns each file's id and whether it was
    /// accepted.</summary>
    public IReadOnlyList<(string Id, bool Accepted)> AcceptBatch(string batch) => Q.Invoke(() =>
        WaitingFiles(Ids.Norm(batch)).Where(f => f.Status == "offered" || WaitsForWifi(f)).Select(f => (f.Id, AcceptFile(f.Id))).ToList());

    /// <summary>Declines every offered file of a copied batch, and cancels those on their way.</summary>
    public void DeclineBatch(string batch) => Q.Invoke(() =>
    {
        foreach (var file in WaitingFiles(Ids.Norm(batch))) CancelFile(file.Id);
    });

    List<FileTransfer> WaitingFiles(string batch) => _files.Values
        .Where(f => !f.Outgoing && f.Batch == batch && f.Group == GroupId && f.Status is "offered" or "active").OrderBy(f => f.Created).ToList();

    List<FileTransfer> BatchFiles(string peer, string batch) =>
        _files.Values.Where(f => !f.Outgoing && f.Peer == peer && f.Batch == batch && f.Group == GroupId).ToList();

    /// <summary>What the user (or the automatic rule) decided for a batch: true accepted, false declined, null not yet.</summary>
    static bool? BatchDecision(List<FileTransfer> files)
    {
        if (files.Any(f => f.Status is "active" or "completed")) return true;
        if (files.Any(f => f.Status == "declined")) return false;
        return null;
    }

    /// <summary>The member's copied batches other than <paramref name="batch"/> that wait for the user as a whole (§12.7).</summary>
    List<List<FileTransfer>> WaitingBatches(string peer, string batch) =>
        _files.Values.Where(f => !f.Outgoing && f.Peer == peer && f.Group == GroupId && f.Batch is not null && f.Batch != batch)
            .GroupBy(f => f.Batch!).Select(g => g.ToList())
            .Where(files => files.Any(f => f.Status == "offered") && files.All(f => f.Status == "offered" || f.Terminal)).ToList();

    bool NewerBatchWaits(string peer, string batch, long copiedAt) =>
        WaitingBatches(peer, batch).Any(files => files.Max(f => f.CopiedAt) > copiedAt);

    /// <summary>Declines the member's older waiting batches; the sender hears it and closes them too.</summary>
    void ReplaceWaitingBatches(string peer, string batch, long copiedAt, PeerSession session)
    {
        foreach (var files in WaitingBatches(peer, batch).Where(files => files.Max(f => f.CopiedAt) <= copiedAt))
            foreach (var file in files.Where(f => f.Status == "offered"))
            {
                var declined = file with { Status = "declined" };
                if (SaveFileTransfer(declined)) ReportFile(declined, session);
            }
    }

    static (string Batch, int Count, long Total, long AgeMs)? ReadBatch(JsonElement offer, long size)
    {
        if (Prop(offer, "clip") is not { ValueKind: JsonValueKind.Object } c || !Guid.TryParseExact(Str(c, "batch"), "D", out var batch) ||
            Long(c, "count") is not { } count || count is < 1 or > Wire.MaxBatchFiles ||
            Long(c, "total") is not { } total || total < size || total > Wire.MaxBatchBytes) return null;
        return (batch.ToString("D"), (int)count, total, Long(c, "ageMs") ?? 0);
    }

    /// <summary>Every file of a copied batch arrived: reports it, applying it when the copy is newer than the last
    /// clipboard action here and syncing is on (PROTOCOL.md §12.7).</summary>
    void CompleteBatch(FileTransfer item)
    {
        if (item.Outgoing || item.Batch is not { } batch) return;
        var files = BatchFiles(item.Peer, batch).OrderBy(f => f.Created).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
        if (files.Count < item.BatchCount || files.Any(f => f.Status != "completed") || !_reportedBatches.Add(batch)) return;
        var copiedAt = files.Max(f => f.CopiedAt);
        var apply = !_paused && copiedAt >= Math.Min(_newestLocalTs, Now());
        if (apply)
        {
            _newestLocalTs = copiedAt;
            _store.State.ClipboardOrder = copiedAt;
            _store.SaveSoon();
        }
        Emit(new NodeEvent.BatchCompleted(batch, item.Peer, apply, files));
    }

    public void DismissFile(string id) => Q.Invoke(() =>
    {
        if (!_files.TryGetValue(id, out var item) || !item.Terminal || (item.Group != GroupId && !item.InLibrary)) return;
        if (!item.Outgoing) { SaveFileTransfer(item with { Hidden = true }); return; }
        _files.Remove(id);
        if (!PersistFileTransfers()) { _files[id] = item; return; }
        DeleteTransferData(item);
        Emit(new NodeEvent.FileTransfersChanged());
    });

    public bool DeleteReceivedFile(string id) => Q.Invoke(() =>
    {
        if (!_files.TryGetValue(id, out var item) || !item.InLibrary) return false;
        if (!SaveFileTransfer(item with { Hidden = true, SavedLocally = false })) return false;
        DeleteTransferData(item);
        return true;
    });

    /// <summary>A received file is saved at <paramref name="place"/> (DESIGN.md §9.13). Nearclip's own copy goes, and the transfer says
    /// where the file is.</summary>
    public bool MarkFileSaved(string id, string place) => Q.Invoke(() =>
    {
        if (!_files.TryGetValue(id, out var item) || !item.InLibrary) return false;
        if (!SaveFileTransfer(item with { SavedLocally = false, SavedTo = place })) return false;
        DeleteTransferData(item);
        return true;
    });

    public bool RetryFile(string id) => Q.Invoke(() =>
    {
        if (!_files.TryGetValue(id, out var item) || item.Group != GroupId || !item.Outgoing || item.Status != "failed" ||
            !_payloads.Exists(item.StorageId)) return false;
        try
        {
            FileDestinations([item.Peer]);
            if (!StartTransfers([OutgoingFile(item.Peer, item.Name, item.Size, item.Sha, item.StorageId)])) return false;
            DismissFile(id);
            return true;
        }
        catch (Exception e) when (IsFileError(e) || e is InvalidOperationException) { return false; }
    });

    bool CanStoreFile(long size)
    {
        var bytes = size + (size + Wire.ChunkSize - 1) / Wire.ChunkSize * 28;
        try { return new DriveInfo(Path.GetPathRoot(FilesDirectory)!).AvailableFreeSpace >= bytes; }
        catch (Exception e) when (IsFileError(e)) { return false; }
    }

    public void ExportReceivedFile(string id, Stream output)
    {
        var item = Q.Invoke(() => _files.GetValueOrDefault(id) is { InLibrary: true } found
            ? found : throw new FileNotFoundException("File is unavailable."));
        _payloads.Export(item, output);
    }

    /// <summary>Writes a received file into a folder of the user under a free name such as "Report (2).pdf" and gives up Nearclip's own copy
    /// (DESIGN.md §9.13). Throws when it cannot be written: then it stays in Nearclip.</summary>
    /// <returns>Where it is.</returns>
    public string SaveReceivedFile(string id, string folder)
    {
        var name = Q.Invoke(() => _files.GetValueOrDefault(id)?.Name) ?? throw new FileNotFoundException("File is unavailable.");
        var path = WholeFile.Add(folder, name, output => ExportReceivedFile(id, output));
        MarkFileSaved(id, path);
        return path;
    }

    /// <summary>Whether files can be written to a folder now: it is there, this user may, and the disk is not full.</summary>
    public static bool CanSaveTo(string folder) => WholeFile.CanWrite(folder);

    void DeleteTransferData(FileTransfer item)
    {
        if (!_files.Values.Any(i => i.Id != item.Id && i.StorageId == item.StorageId && i.NeedsStorage))
            _payloads.Delete(item.StorageId);
    }

    void ClearFileWindow(string id)
    {
        _filePulls.Remove(id);
        _remotePausedFiles.Remove(id);
    }

    void FilePolicyChanged(string peer, SyncPolicy old, SyncPolicy updated)
    {
        if (_online.GetValueOrDefault(peer) is { } session && FilePeer(session) == peer)
        {
            foreach (var item in _files.Values.Where(i => i.Peer == peer && i.Group == GroupId && i.Status == "active").ToArray())
            {
                var enabled = item.Outgoing ? updated.Send : updated.Receive;
                var previouslyEnabled = item.Outgoing ? old.Send : old.Receive;
                if (enabled == previouslyEnabled) continue;
                if (!enabled) PauseFile(item, session);
                else if (!item.Outgoing) ReviewFile(item, session);
            }
            if (updated.Send && !old.Send) OfferFiles(session);
        }
        Emit(new NodeEvent.FileTransfersChanged());
    }

    void CloseFileSession(PeerSession session)
    {
        foreach (var id in _filePulls.Where(p => p.Value.Session == session).Select(p => p.Key).ToArray()) _filePulls.Remove(id);
        foreach (var id in _remotePausedFiles.Where(p => p.Value == session).Select(p => p.Key).ToArray()) _remotePausedFiles.Remove(id);
    }

    void DiscardInactiveTransfers()
    {
        foreach (var item in _files.Values.Where(i => i.Group != GroupId && (!i.Terminal || (i.Outgoing && i.Status == "failed"))).ToArray())
        {
            if (!SaveFileTransfer(item with { Hidden = true, Status = "cancelled" })) continue;
            ClearFileWindow(item.Id);
            DeleteTransferData(item);
        }
        Emit(new NodeEvent.FileTransfersChanged());
    }

    void RetryFilePulls(DateTime now)
    {
        foreach (var (id, pull) in _filePulls.ToArray())
        {
            var elapsed = (now - pull.Updated).TotalSeconds;
            if (elapsed < 8) continue;
            if (!_files.TryGetValue(id, out var item) || item.Group != GroupId || item.Status != "active" ||
                _remotePausedFiles.ContainsKey(id) || FilePeer(pull.Session) != item.Peer || !FilePolicy(item.Peer).Receive)
            {
                _filePulls.Remove(id);
                continue;
            }
            if (!pull.Waiting)
            {
                _filePulls[id] = pull with { Waiting = true };
                Emit(new NodeEvent.FileTransfersChanged());
            }
            if (elapsed >= (15 << Math.Min(2, pull.Retry)))
                RestartFilePull(item, pull.Session, Math.Min(2, pull.Retry + 1));
        }
    }

    void UpdateFileProgress(FileTransfer item)
    {
        _files[item.Id] = item;
        Emit(new NodeEvent.FileTransfersChanged());
    }

    bool SaveFileTransfer(FileTransfer item)
    {
        var old = _files.GetValueOrDefault(item.Id);
        _files[item.Id] = item;
        if (PersistFileTransfers())
        {
            Emit(new NodeEvent.FileTransfersChanged());
            return true;
        }
        if (old is not null) _files[item.Id] = old;
        else _files.Remove(item.Id);
        return false;
    }

    bool PersistFileTransfers()
    {
        try
        {
            _fileVault!.Write(FileJournal, JsonSerializer.SerializeToUtf8Bytes(_files.Values));
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (CryptographicException) { return false; }
    }

    /// <summary>The device whose files go over this session. Files wait for a network (PROTOCOL.md §16.10).</summary>
    string? FilePeer(PeerSession session) => !_paused && session.SupportsFiles && !session.IsClosed && session.Route != PeerRoute.Nearby &&
        session.PeerId is { } peer && _online.GetValueOrDefault(peer) == session && IsActive(peer) ? peer : null;

    PeerSession? FileSession(string peer) => _online.GetValueOrDefault(peer) is { } session && FilePeer(session) is not null ? session : null;

    void OfferFiles(PeerSession session)
    {
        if (FilePeer(session) is not { } peer) return;
        foreach (var item in _files.Values.Where(i => i.Group == GroupId && i.Peer == peer).ToArray())
        {
            // Copied files that wait for a device that does not get any now (§14.5).
            if (item.Outgoing && !item.Terminal && item.Batch is not null && !RuleAllows(peer, RuleKind.File, item.CopiedAt)) CancelFile(item.Id);
            else if (item.Outgoing && !item.Terminal && FilePolicy(peer).Send) OfferFile(item, session);
            else if (item.Terminal && item.Status != "completed") ReportFile(item, session);
        }
        Emit(new NodeEvent.FileTransfersChanged());
    }

    /// <summary>A file of a copied batch carries the batch and the age of the copy at every (re)offer (§12.7).</summary>
    void OfferFile(FileTransfer item, PeerSession session) => session.SendJson(WireJson.Object(w =>
    {
        w.WriteString("t", "file_offer");
        w.WriteString("id", item.Id);
        w.WriteString("name", item.Name);
        w.WriteNumber("size", item.Size);
        w.WriteString("sha", item.Sha);
        if (item.Batch is { } batch && session.SupportsFileClips)
        {
            w.WriteStartObject("clip");
            w.WriteString("batch", batch);
            w.WriteNumber("count", item.BatchCount);
            w.WriteNumber("total", item.BatchTotal);
            w.WriteNumber("ageMs", Math.Clamp(Now() - item.CopiedAt, 0, Wire.MaxAgeMs));
            w.WriteEndObject();
        }
    }));

    static void ReportFile(FileTransfer item, PeerSession session) => ReportFile(item.Id, item.Status, session);

    static void ReportFile(string id, string state, PeerSession session) =>
        session.SendJson(JsonSerializer.SerializeToUtf8Bytes(new { t = "file_status", id, status = state }));

    void HandleFileMessage(PeerSession session, string type, JsonElement message)
    {
        if (FilePeer(session) is not { } peer || !Guid.TryParseExact(Str(message, "id"), "D", out var guid)) return;
        var id = guid.ToString("D");
        var item = _files.GetValueOrDefault(id);
        if (item is not null && (item.Peer != peer || item.Group != GroupId)) return;
        var policy = FilePolicy(peer);
        switch (type)
        {
            case "file_offer":
                if (Str(message, "name") is not { } name || Encoding.UTF8.GetByteCount(name) > 640 ||
                    Long(message, "size") is not { } size || size < 0 || size > FileSizeLimit ||
                    Str(message, "sha") is not { Length: 64 } sha || !sha.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f')) return;
                if (item is not null)
                {
                    if (item.Outgoing || item.Size != size || item.Sha != sha) return;
                    if (item.Terminal) ReportFile(item, session);
                    else
                    {
                        // Offered again after a reconnect, maybe over another network (§14.6).
                        _remotePausedFiles.Remove(id);
                        if (policy.Receive) ReviewFile(item, session);
                        Emit(new NodeEvent.FileTransfersChanged());
                    }
                }
                else if (!policy.Receive)
                    ReportFile(id, "declined", session);
                else
                {
                    var now = Now();
                    var batch = session.SupportsFileClips ? ReadBatch(message, size) : null;
                    var copiedAt = batch is { } c ? now - Math.Clamp(c.AgeMs, 0, Wire.MaxAgeMs) : 0;
                    var others = batch is { } known ? BatchFiles(peer, known.Batch) : [];
                    var decided = BatchDecision(others);
                    // The user declined this batch as a whole, the rule of this device leaves copied files out (§14.5), or there is more in
                    // the batch than its first offer said (§14.6).
                    if (decided == false || (batch is { } b && (!RuleAllows(DeviceId, RuleKind.File, copiedAt, RuleSlack) ||
                        others.Any(f => f.BatchCount != b.Count || f.BatchTotal != b.Total) ||
                        others.Count >= b.Count || others.Sum(f => f.Size) + size > b.Total)))
                    {
                        ReportFile(id, "declined", session);
                        return;
                    }
                    // A copied batch is taken whole or not at all (§12.7), other files one by one.
                    var offer = new FileTransfer(id, peer, GroupId, SafeFileName(name), size, sha, false, now, decided == true ? "active" : "offered",
                        Batch: batch?.Batch, BatchCount: batch?.Count ?? 0, BatchTotal: batch?.Total ?? 0, CopiedAt: copiedAt, OverMobile: others.Any(f => f.OverMobile));
                    var automatic = decided == true ? CanStoreFile(size) : ReceptionOf(offer, session) == FileReception.Accept && CanStoreFile(Missing(offer));
                    // Only the newest copy waiting for the user matters (§12.7): it replaces the member's older waiting copies,
                    // and a copy older than one already waiting is declined. This comes before the capacity check, so a
                    // journal that copies nobody opened filled up frees itself.
                    if (batch is { } waiting && decided is null && !automatic)
                    {
                        if (NewerBatchWaits(peer, waiting.Batch, copiedAt))
                        {
                            ReportFile(id, "declined", session);
                            return;
                        }
                        ReplaceWaitingBatches(peer, waiting.Batch, copiedAt, session);
                    }
                    if (!HasFileCapacity())
                    {
                        ReportFile(id, "declined", session);
                        return;
                    }
                    if (automatic) TakeFile(offer, session);
                    else SaveFileTransfer(offer with { Status = "offered" });
                }
                break;
            case "file_pause":
                if (item is null || item.Terminal || !session.SupportsFileWindow) return;
                _remotePausedFiles[id] = session;
                _filePulls.Remove(id);
                Emit(new NodeEvent.FileTransfersChanged());
                break;
            case "file_pull":
                if (item is not { Outgoing: true, Terminal: false } || !policy.Send ||
                    Long(message, "index") is not { } index || index < 0 || index > uint.MaxValue) return;
                var offset = index * Wire.ChunkSize;
                if (offset >= item.Size) return;
                _remotePausedFiles.Remove(id);
                var active = item with { Status = "active", Bytes = Math.Max(item.Bytes, offset) };
                if (item.Status != "active")
                {
                    if (!SaveFileTransfer(active)) return;
                }
                else UpdateFileProgress(active);
                var count = session.SupportsFileWindow ? Math.Clamp(Long(message, "count") ?? 1, 1, 4) : 1;
                try
                {
                    for (long i = index; i < index + count && i <= uint.MaxValue && i * Wire.ChunkSize < item.Size; i++)
                        session.SendChunk(id, (uint)i, _payloads.Read(item, i));
                }
                catch (Exception e) when (IsFileError(e)) { FailFile(item, session); }
                break;
            case "file_status":
                if (item is null || item.Terminal || Str(message, "status") is not { } state) return;
                if (item.Outgoing ? state is not ("completed" or "declined" or "failed" or "cancelled") :
                    state is not ("failed" or "cancelled")) return;
                if (SaveFileTransfer(item with { Status = state, Bytes = state == "completed" ? item.Size : item.Bytes }) &&
                    (!item.Outgoing || state != "failed"))
                    DeleteTransferData(item);
                ClearFileWindow(id);
                break;
        }
    }

    bool HandleFileChunk(PeerSession session, string id, uint index, ReadOnlyMemory<byte> data)
    {
        if (!_files.TryGetValue(id, out var item) || item.Outgoing) return false;
        if (item.Group != GroupId || item.Status != "active" || FilePeer(session) != item.Peer || !FilePolicy(item.Peer).Receive ||
            !_filePulls.TryGetValue(id, out var pull) || pull.Session != session) return true;
        var offset = (long)index * Wire.ChunkSize;
        if (offset != pull.Received || offset >= pull.End ||
            data.Length != Math.Min(Wire.ChunkSize, item.Size - offset)) return true;
        try
        {
            _payloads.Append(item, index, data.Span);
            pull = pull with { Received = offset + data.Length, Updated = DateTime.UtcNow, Waiting = false, Retry = 0 };
            _filePulls[id] = pull;
            var updated = item with { Bytes = pull.Received };
            UpdateFileProgress(updated);
            if (pull.Received == pull.End) PullFile(updated, pull.Received, session);
        }
        catch (Exception e) when (IsFileError(e)) { FailFile(item, session); }
        return true;
    }

    void RestartFilePull(FileTransfer item, PeerSession session, int retry = 0)
    {
        try { PullFile(item, _payloads.Length(item, recover: true), session, retry); }
        catch (Exception e) when (IsFileError(e)) { FailFile(item, session); }
    }

    void PullFile(FileTransfer item, long received, PeerSession session, int retry = 0)
    {
        if (received == item.Size) { _filePulls.Remove(item.Id); FinishFile(item, session); }
        else if (received > item.Size) FailFile(item, session);
        else
        {
            var count = Math.Min((item.Size - received + Wire.ChunkSize - 1) / Wire.ChunkSize,
                session.SupportsFileWindow ? 4 : 1);
            _filePulls[item.Id] = new FilePull(session, received, Math.Min(item.Size, received + count * Wire.ChunkSize), DateTime.UtcNow, retry);
            var request = new Dictionary<string, object> { ["t"] = "file_pull", ["id"] = item.Id, ["index"] = received / Wire.ChunkSize };
            if (session.SupportsFileWindow) request["count"] = count;
            session.SendJson(JsonSerializer.SerializeToUtf8Bytes(request));
        }
    }

    void FinishFile(FileTransfer item, PeerSession session)
    {
        var verifying = _fileVerification.ContainsKey(item.Id);
        _fileVerification[item.Id] = session;
        if (verifying) return;
        _ = Task.Run(() =>
        {
            bool valid;
            try
            {
                valid = _payloads.Verify(item);
            }
            catch (Exception e) when (IsFileError(e)) { valid = false; }
            Q.Post(() =>
            {
                if (!_fileVerification.Remove(item.Id, out var latest)) return;
                if (_files.GetValueOrDefault(item.Id)?.Status != "active" || item.Group != GroupId || !IsActive(item.Peer))
                {
                    return;
                }
                if (!valid) { FailFile(item, latest); return; }
                var completed = item with { Status = "completed", Bytes = item.Size };
                if (!SaveFileTransfer(completed)) return;
                ReportFile(completed, latest);
                if (completed.Batch is null) Emit(new NodeEvent.FileReceived(completed));
                else CompleteBatch(completed);
            });
        });
    }

    void FailFile(FileTransfer item, PeerSession session)
    {
        var failed = item with { Status = "failed" };
        if (!SaveFileTransfer(failed)) return;
        ClearFileWindow(item.Id);
        if (!item.Outgoing) DeleteTransferData(item);
        ReportFile(failed, session);
    }
}
