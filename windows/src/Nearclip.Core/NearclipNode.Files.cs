using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>A file transfer (PROTOCOL.md §6.8). <see cref="Batch"/>, <see cref="BatchCount"/>, <see cref="BatchTotal"/> and
/// <see cref="CopiedAt"/> (this device's clock) describe the copied batch it belongs to (§12.7), if any.</summary>
public sealed record FileTransfer(string Id, string Peer, string Group, string Name, long Size, string Sha,
    bool Outgoing, long Created, string Status, long Bytes = 0,
    bool Hidden = false, bool SavedLocally = true, string? PayloadId = null, string? WaitReason = null,
    string? Batch = null, int BatchCount = 0, long BatchTotal = 0, long CopiedAt = 0)
{
    internal string StorageId => PayloadId ?? Id;
    public bool InLibrary => !Outgoing && Status == "completed" && SavedLocally && Bytes >= 0;
    public bool Terminal => Status is "completed" or "declined" or "cancelled" or "failed";
}

public sealed partial class NearclipNode
{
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
        var legacy = _files.Values.Where(i => i.InLibrary || !i.Terminal || (i.Outgoing && i.Status == "failed")).ToArray();
        _ = Task.Run(() =>
        {
            foreach (var item in legacy)
                try { _payloads.Migrate(item); }
                catch (Exception e) when (IsFileError(e)) { }
        });
    }

    public bool? SupportsFiles(string peer) => Q.Invoke(() => _online.GetValueOrDefault(peer)?.SupportsFiles);

    public IReadOnlyList<FileTransfer> FileTransfers() => Q.Invoke(() => _files.Values
        .Where(i => i.InLibrary || (i.Group == GroupId && i.Bytes >= 0 && !i.Hidden))
        .OrderByDescending(i => i.Created).Select(i =>
        {
            if (i.Group != GroupId) return i with { Hidden = true };
            if (i.Status != "active" && !(i.Outgoing && i.Status == "waiting")) return i;
            var policy = FilePolicy(i.Peer);
            var reason = (i.Outgoing ? !policy.Send : !policy.Receive) ? "policy" :
                _remotePausedFiles.ContainsKey(i.Id) ? "peer_policy" :
                _filePulls.GetValueOrDefault(i.Id) is { } pull && (pull.Waiting || pull.Retry > 0)
                    ? "stalled" : null;
            return i with { WaitReason = reason };
        }).ToArray());

    /// <summary>The last path component without control characters, in Unicode NFC (PROTOCOL.md §6.8): applied to names
    /// this device offers and to names it receives.</summary>
    internal static string SafeFileName(string raw)
    {
        var name = raw;
        try
        {
            if (!name.IsNormalized(NormalizationForm.FormC)) name = name.Normalize(NormalizationForm.FormC);
        }
        catch (ArgumentException)
        {
            // Ill-formed UTF-16 (a lone surrogate) cannot be normalized: keep it as it is.
        }
        var last = name.Replace('\\', '/').Split('/').Last();
        var safe = new string(last.Where(ch => !char.IsControl(ch)).Take(160).ToArray()).Trim();
        return safe is "" or "." or ".." ? "File" : safe;
    }

    static bool IsFileError(Exception e) => e is IOException or UnauthorizedAccessException or CryptographicException;

    public string QueueFile(string path, string peer, string? name = null)
    {
        using var input = File.OpenRead(path);
        return QueueFile(input, name ?? Path.GetFileName(path), peer);
    }

    /// <summary>Stages the source on the caller's I/O thread so the original can be moved immediately afterwards.</summary>
    public string QueueFile(Stream input, string name, string peer)
    {
        var group = Q.Invoke(() => { EnsureFileDestination(peer); return GroupId; });
        var id = Ids.New();
        try
        {
            var (size, sha) = _payloads.Stage(input, id, FileSizeLimit);
            return Q.Invoke(() =>
            {
                if (GroupId != group) throw new InvalidOperationException("The paired group changed.");
                EnsureFileDestination(peer);
                return EnqueueFile(id, size, sha, name, peer);
            });
        }
        catch { _payloads.Delete(id); throw; }
    }

    /// <summary>A copied image that is too large for a clip, sent as a file. Its location is removed like a clip's (PROTOCOL.md
    /// §13.5); other files are never changed.</summary>
    public string QueueImage(byte[] data, string name, string peer)
    {
        using var input = new MemoryStream(Q.Invoke(() => _removesPhotoLocation) ? ImageLocation.Remove(data) : data, writable: false);
        return QueueFile(input, name, peer);
    }

    SyncPolicy FilePolicy(string peer) => _store.State.Policies.GetValueOrDefault(peer) ?? new();
    bool FileMember(string peer) => _store.Members.GetValueOrDefault(peer) is { Removed: false };

    void EnsureFileDestination(string peer)
    {
        if (_paused || peer == DeviceId || !FileMember(peer) || !FilePolicy(peer).Send ||
            _online.GetValueOrDefault(peer) is { SupportsFiles: false })
            throw new InvalidOperationException("File transfers are unavailable for this device.");
        if (!HasFileCapacity()) throw new IOException("Transfer journal is full.");
    }

    bool HasFileCapacity()
    {
        var expired = _files.Values.Where(i => (i.Bytes < 0 || i.Hidden) && !i.InLibrary).OrderByDescending(i => i.Created).Skip(RetainedReceipts).ToArray();
        foreach (var item in expired) _files.Remove(item.Id);
        if (expired.Length > 0 && !PersistFileTransfers())
            foreach (var item in expired) _files[item.Id] = item;
        return _files.Values.Count(i => i.Group == GroupId && !i.Terminal) < FileJournalCapacity;
    }

    string EnqueueFile(string id, long size, string sha, string name, string peer, string? payloadId = null)
    {
        var item = new FileTransfer(id, peer, GroupId, SafeFileName(name), size, sha, true, Now(), "waiting", PayloadId: payloadId);
        if (!SaveFileTransfer(item)) throw new IOException("Could not save the transfer.");
        if (_online.GetValueOrDefault(peer) is { SupportsFiles: true } session) OfferFile(item, session);
        return id;
    }

    public bool AcceptFile(string id) => Q.Invoke(() =>
    {
        if (!_files.TryGetValue(id, out var item) || item.Group != GroupId || item.Outgoing || item.Status != "offered" ||
            !FileMember(item.Peer) || !FilePolicy(item.Peer).Receive)
            return false;
        if (!CanStoreFile(item.Size)) return false;

        var accepted = item with { Status = "active" };
        if (!SaveFileTransfer(accepted)) return false;
        if (!_paused && _online.GetValueOrDefault(item.Peer) is { SupportsFiles: true } session) PullFile(accepted, 0, session);
        return true;
    });

    public void CancelFile(string id) => Q.Invoke(() =>
    {
        if (!_files.TryGetValue(id, out var item) || item.Group != GroupId || item.Terminal) return;
        var updated = item with { Status = item.Status == "offered" ? "declined" : "cancelled" };
        if (!SaveFileTransfer(updated)) return;
        ClearFileWindow(id);
        DeleteTransferData(item);
        if (_online.GetValueOrDefault(item.Peer) is { SupportsFiles: true } session) ReportFile(updated, session);
    });

    // ================================================================ copied files (§12.7)

    /// <summary>"Receive copied files automatically" (default on for computers): batches up to 30,000,000 bytes are taken
    /// without asking.</summary>
    public void SetAutoReceiveCopiedFiles(bool on) => Q.Post(() => _autoReceiveCopiedFiles = on);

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
                .Where(s => s.SupportsFileClips && FilePeer(s) is { } peer && FilePolicy(peer).Send)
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
            if (GroupId != group || _files.Values.Count(i => i.Group == GroupId && !i.Terminal) + peers.Count * staged.Count > FileJournalCapacity)
                return null;
            var now = Now();
            var items = peers.SelectMany(peer => staged.Select(f => new FileTransfer(Ids.New(), peer, GroupId, SafeFileName(f.Name), f.Size, f.Sha,
                true, now, "waiting", PayloadId: f.Payload, Batch: batch, BatchCount: staged.Count, BatchTotal: total, CopiedAt: copied))).ToList();
            foreach (var item in items) _files[item.Id] = item;
            if (!PersistFileTransfers())
            {
                foreach (var item in items) _files.Remove(item.Id);
                return null;
            }
            Emit(new NodeEvent.FileTransfersChanged());
            foreach (var item in items)
                if (_online.GetValueOrDefault(item.Peer) is { SupportsFiles: true } session && FilePeer(session) == item.Peer) OfferFile(item, session);
            return new CopiedBatch(batch, items.Select(i => i.Id).ToList());
        });
        if (result is null) foreach (var f in staged) _payloads.Delete(f.Payload);
        return result;
    }

    /// <summary>Accepts every offered file of a copied batch. Returns each file's id and whether it was accepted.</summary>
    public IReadOnlyList<(string Id, bool Accepted)> AcceptBatch(string batch) => Q.Invoke(() =>
        OfferedFiles(Ids.Norm(batch)).Select(id => (id, AcceptFile(id))).ToList());

    /// <summary>Declines every offered file of a copied batch.</summary>
    public void DeclineBatch(string batch) => Q.Invoke(() =>
    {
        foreach (var id in OfferedFiles(Ids.Norm(batch))) CancelFile(id);
    });

    List<string> OfferedFiles(string batch) => _files.Values
        .Where(f => !f.Outgoing && f.Batch == batch && f.Group == GroupId && f.Status == "offered")
        .OrderBy(f => f.Created).Select(f => f.Id).ToList();

    /// <summary>What the user (or the automatic rule) decided for a batch: true accepted, false declined, null not yet.</summary>
    bool? BatchDecision(string peer, string batch)
    {
        var files = _files.Values.Where(f => !f.Outgoing && f.Peer == peer && f.Batch == batch && f.Group == GroupId).ToList();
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
        var files = _files.Values.Where(f => !f.Outgoing && f.Batch == batch && f.Peer == item.Peer && f.Group == GroupId)
            .OrderBy(f => f.Created).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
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

    public bool RetryFile(string id) => Q.Invoke(() =>
    {
        if (!_files.TryGetValue(id, out var item) || item.Group != GroupId || !item.Outgoing || item.Status != "failed" ||
            !_payloads.Exists(item.StorageId)) return false;
        try
        {
            EnsureFileDestination(item.Peer);
            EnqueueFile(Ids.New(), item.Size, item.Sha, item.Name, item.Peer, item.StorageId);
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

    void DeleteTransferData(FileTransfer item)
    {
        if (!_files.Values.Any(i => i.Id != item.Id && i.StorageId == item.StorageId))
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
                if (!enabled)
                {
                    _filePulls.Remove(item.Id);
                    if (session.SupportsFileWindow)
                        session.SendJson(JsonSerializer.SerializeToUtf8Bytes(new { t = "file_pause", id = item.Id }));
                }
                else if (!item.Outgoing && !_remotePausedFiles.ContainsKey(item.Id)) RestartFilePull(item, session);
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

    string? FilePeer(PeerSession session) => !_paused && session.SupportsFiles && !session.IsClosed &&
        session.PeerId is { } peer && _online.GetValueOrDefault(peer) == session && FileMember(peer) ? peer : null;

    void OfferFiles(PeerSession session)
    {
        if (FilePeer(session) is not { } peer) return;
        foreach (var item in _files.Values.Where(i => i.Group == GroupId && i.Peer == peer))
        {
            if (item.Outgoing && !item.Terminal && FilePolicy(peer).Send) OfferFile(item, session);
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
                    else if (item.Status == "active")
                    {
                        _remotePausedFiles.Remove(id);
                        if (policy.Receive && _filePulls.GetValueOrDefault(id)?.Session != session) RestartFilePull(item, session);
                        Emit(new NodeEvent.FileTransfersChanged());
                    }
                }
                else if (!policy.Receive)
                    ReportFile(id, "declined", session);
                else
                {
                    var now = Now();
                    var batch = session.SupportsFileClips ? ReadBatch(message, size) : null;
                    var decided = batch is { } known ? BatchDecision(peer, known.Batch) : null;
                    if (decided == false)
                    {
                        // The user declined this batch as a whole.
                        ReportFile(id, "declined", session);
                        return;
                    }
                    // A copied batch is taken whole when the setting is on and it is at most 30,000,000 bytes (§12.7);
                    // other files one by one up to that size (§6.8).
                    var automatic = batch is { } b
                        ? decided == true ? CanStoreFile(size) : _autoReceiveCopiedFiles && b.Total <= AutomaticTransferLimit && CanStoreFile(b.Total)
                        : size <= AutomaticTransferLimit && CanStoreFile(size);
                    var copiedAt = batch is { } c ? now - Math.Clamp(c.AgeMs, 0, Wire.MaxAgeMs) : 0;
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
                    var offer = new FileTransfer(id, peer, GroupId, SafeFileName(name), size, sha, false, now,
                        automatic ? "active" : "offered", Batch: batch?.Batch, BatchCount: batch?.Count ?? 0, BatchTotal: batch?.Total ?? 0,
                        CopiedAt: copiedAt);
                    if (SaveFileTransfer(offer) && automatic) PullFile(offer, 0, session);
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
                if (_files.GetValueOrDefault(item.Id)?.Status != "active" || item.Group != GroupId || !FileMember(item.Peer))
                {
                    return;
                }
                if (!valid) { FailFile(item, latest); return; }
                var completed = item with { Status = "completed", Bytes = item.Size };
                if (!SaveFileTransfer(completed)) return;
                ReportFile(completed, latest);
                CompleteBatch(completed);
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
