using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nearclip.Core;

/// <summary>The clear marker of a group (PROTOCOL.md §12.2): <see cref="At"/> in this device's clock.</summary>
internal sealed record ClearMarker(string Id, long At, string GroupId);

/// <summary>A pin change for a clip that is not stored yet (PROTOCOL.md §12.4); <see cref="At"/> is when it arrived.</summary>
internal sealed record PendingPin(bool Pinned, long Ts, long At);

/// <summary>The same for a folder (PROTOCOL.md §14.3).</summary>
internal sealed record PendingFolder(string Name, long Ts, long At);

/// <summary>And for keywords (PROTOCOL.md §15.2).</summary>
internal sealed record PendingKeywords(string[] Words, long Ts, long At);

/// <summary>A group this device merged out of (PROTOCOL.md §5.3). Its key stays in the secret store for a while, so that
/// members that were away can still be handed the new group.</summary>
/// <param name="Members">Everyone who knows the key. Once one of them is removed, the key must not open anything.</param>
/// <param name="Waiting">Members not seen in the new group yet.</param>
internal sealed record PreviousGroup(string Id, long MergedAt, List<string> Members, List<string> Waiting)
{
    public const long LifetimeMs = 30L * 86_400_000;
    public const int Limit = 8;
}

/// <summary>Persistent node state: <c>state.json</c>, <c>history.json</c> and <c>blobs/</c>. Owned by the node queue;
/// file writes happen on a background queue.</summary>
internal sealed class NodeStore : IDisposable
{
    internal sealed class PersistedState
    {
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string GroupId { get; set; } = "";
        public long JoinedAt { get; set; }
        public List<MemberRecord> Members { get; set; } = [];
        public Dictionary<string, List<Endpoint>> Endpoints { get; set; } = new();
        public Dictionary<string, long> LastSeen { get; set; } = new();
        public Dictionary<string, long> Tombstones { get; set; } = new();
        /// <summary>Tombstones recorded by applying a clear marker (PROTOCOL.md §12.2), dropped with the tombstone. <c>inv</c>
        /// leaves them out for <c>clear1</c> peers: they apply the marker, which keeps the clips pinned there.</summary>
        public HashSet<string> ClearTombstones { get; set; } = new();
        public long ClipboardOrder { get; set; }
        public Dictionary<string, SyncPolicy> Policies { get; set; } = new();
        public ClearMarker? Clear { get; set; }
        public Dictionary<string, PendingPin> PendingPins { get; set; } = new();
        public Dictionary<string, PendingFolder> PendingFolders { get; set; } = new();
        public Dictionary<string, PendingKeywords> PendingKeywords { get; set; } = new();
        /// <summary>What the devices of the group get, by device (PROTOCOL.md §14.5).</summary>
        public Dictionary<string, RuleItem> Rules { get; set; } = new();
        /// <summary>When this device installed a rotated group key (PROTOCOL.md §12.8); 0: not in this group.</summary>
        public long RekeyedAt { get; set; }
        /// <summary>Per member: when its latest session started (or it joined).</summary>
        public Dictionary<string, long> SessionAt { get; set; } = new();
        /// <summary>Groups this device merged out of whose members have not all followed yet, oldest first (PROTOCOL.md §5.3).</summary>
        public List<PreviousGroup> Previous { get; set; } = [];
    }

    internal sealed class PersistedClip
    {
        public Clip Clip { get; set; } = null!;
        public string GroupId { get; set; } = "";
        public bool Pinned { get; set; }
        public long ReceivedAt { get; set; }
        public string? SrcName { get; set; }
        public string? SrcPlatform { get; set; }
        public bool LocalOnly { get; set; }
        public bool TextFile { get; set; }
        public long? LocalOrder { get; set; }
        public bool? Delivered { get; set; }
        public long PinTs { get; set; }
        public string? Refused { get; set; }
        /// <summary>The clip's <c>html</c> / <c>rtf</c> live in <c>blobs/&lt;id&gt;.fmt</c>.</summary>
        public bool FormatFile { get; set; }
        public string? ImageText { get; set; }
        public string? Folder { get; set; }
        public long FolderTs { get; set; }
        public string? Title { get; set; }
        public long? RestoredAt { get; set; }
        public bool Renewed { get; set; }
        public string[]? Keywords { get; set; }
        public long KeywordsTs { get; set; }
        public string? LinkPicture { get; set; }
    }

    sealed class PersistedHistory
    {
        public List<PersistedClip> Clips { get; set; } = [];
    }

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    const int InlineTextLimit = 256 * 1024;

    readonly LocalVault _vault;
    readonly object _cacheLock = new();
    readonly string _cache = Path.Combine(Path.GetTempPath(), "nearclip-preview-" + Guid.NewGuid());
    readonly string _directory;
    readonly string _blobs;
    readonly SerialQueue _owner;
    readonly SerialQueue _io = new("nearclip-store-io");
    readonly List<StoredClip> _history = [];
    readonly Dictionary<string, StoredClip> _byId = new();
    bool _saveScheduled;
    bool _disposed;

    public PersistedState State { get; }
    public Dictionary<string, MemberRecord> Members { get; set; }
    /// <summary>How many days text with links and images are kept, 0 for ever (PROTOCOL.md §14.1).</summary>
    public int TextDays { get; set; } = 30;
    public int ImageDays { get; set; } = 30;
    public int MaxItems { get; set; } = 1000;
    public IReadOnlyList<StoredClip> History => _history;
    public string BlobDirectory => _blobs;

    public NodeStore(string directory, string defaultName, SerialQueue owner, ISecretStore secrets)
    {
        _vault = new LocalVault(secrets);
        Directory.CreateDirectory(_cache);
        _directory = directory;
        _blobs = Path.Combine(directory, "blobs");
        _owner = owner;
        Directory.CreateDirectory(_blobs);
        foreach (var path in Directory.EnumerateFiles(_blobs).Where(p => Path.GetExtension(p) is ".bin" or ".txt")) _vault.Protect(path);
        State = TryRead<PersistedState>("state.json") ?? new PersistedState
        {
            DeviceId = Ids.New(),
            DeviceName = defaultName,
            GroupId = Ids.New(),
            JoinedAt = Clock.NowMs(),
        };
        State.DeviceId = Ids.Norm(State.DeviceId);
        Members = new Dictionary<string, MemberRecord>();
        foreach (var stored in State.Members)
        {
            // Versions before 1.7 took any time from other devices, also one that no later change can follow.
            var m = Wire.IsTime(stored.UpdatedAt) ? stored : stored with { UpdatedAt = 0 };
            if (!Members.TryGetValue(m.Id, out var cur) || m.UpdatedAt > cur.UpdatedAt) Members[m.Id] = m;
        }
        var hist = TryRead<PersistedHistory>("history.json");
        if (hist is not null)
        {
            foreach (var pc in hist.Clips)
            {
                if (pc.Clip is null) continue;
                var clip = pc.Clip;
                if (pc.TextFile)
                {
                    try { clip = clip with { Text = System.Text.Encoding.UTF8.GetString(_vault.Read(TextPath(clip.Id))) }; }
                    catch (IOException) { continue; }
                }
                clip = pc.FormatFile ? ReadFormats(clip) : clip with { Html = null, Rtf = null };
                // A pin from before pins synced (1.3, no pinTs) is the oldest possible pin change: it is advertised, and a
                // later pin or unpin on another device still wins (PROTOCOL.md §12.4). So is one with a time that does not count.
                // Saved with the next snapshot.
                var pinTs = Wire.IsTime(pc.PinTs) ? pc.PinTs : pc.Pinned && clip.IsPinnable ? 1 : 0;
                var sc = new StoredClip(clip, pc.GroupId, pc.Pinned, pc.ReceivedAt, pc.SrcName, pc.SrcPlatform, pc.LocalOnly, pc.LocalOrder, pc.Delivered,
                    pinTs, pc.Refused, pc.ImageText, pc.Folder ?? "", pc.FolderTs, pc.Title, pc.RestoredAt, pc.Renewed, pc.KeywordsTs, pc.LinkPicture)
                    { Keywords = pc.Keywords ?? [] };
                if (_byId.TryAdd(sc.Id, sc)) _history.Add(sc);
            }
            _history.Sort((a, b) => b.OrderingTs.CompareTo(a.OrderingTs));
            // Files without an item: Nearclip was ended while it restored a backup, or before it saved what had just arrived.
            foreach (var path in Directory.EnumerateFiles(_blobs).ToList())
                if (Path.GetExtension(path) is ".bin" or ".txt" or ".fmt" && !_byId.ContainsKey(Path.GetFileNameWithoutExtension(path))) TryDelete(path);
        }
    }

    T? TryRead<T>(string name) where T : class
    {
        try
        {
            var path = Path.Combine(_directory, name);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<T>(_vault.Read(path), JsonOptions);
        }
        // A file that cannot be opened now is no reason to start anew: the next snapshot would replace the group and the history.
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)) { return null; }
    }

    string RawBlobPath(string id) => Path.Combine(_blobs, id + ".bin");
    public string BlobPath(string id) {
        lock (_cacheLock) {
            var path = Path.Combine(_cache, id + ".bin");
            if (!File.Exists(path) && ReadBlob(id) is { } data) File.WriteAllBytes(path, data);
            return path;
        }
    }
    string TextPath(string id) => Path.Combine(_blobs, id + ".txt");
    string FormatPath(string id) => Path.Combine(_blobs, id + ".fmt");

    /// <summary>Formats are written once, next to the clip, so that history.json stays small (PROTOCOL.md §12.5).</summary>
    Clip WriteFormats(Clip clip)
    {
        if (!clip.HasFormats) return clip;
        try
        {
            _vault.Write(FormatPath(clip.Id), JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string?> { ["html"] = clip.Html, ["rtf"] = clip.Rtf }));
            return clip;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return clip with { Html = null, Rtf = null };
        }
    }

    Clip ReadFormats(Clip clip)
    {
        try
        {
            using var doc = JsonDocument.Parse(_vault.Read(FormatPath(clip.Id)));
            return clip with { Html = WireJson.ValidHtml(WireJson.Str(doc.RootElement, "html")), Rtf = WireJson.ValidRtf(WireJson.Str(doc.RootElement, "rtf")) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return clip with { Html = null, Rtf = null };
        }
    }

    public byte[]? ReadBlob(string id)
    {
        try { return _vault.Read(RawBlobPath(id)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException) { return null; }
    }

    public bool Has(string id) => _byId.ContainsKey(id);
    public StoredClip? Get(string id) => _byId.GetValueOrDefault(id);
    public bool HasBlob(string id) => File.Exists(RawBlobPath(id));

    public void Add(StoredClip clip, byte[]? blob)
    {
        if (_byId.ContainsKey(clip.Id)) return;
        if (blob is not null) _vault.Write(RawBlobPath(clip.Id), blob);
        if (clip.Clip.HasFormats) clip = clip with { Clip = WriteFormats(clip.Clip) };
        var idx = _history.FindIndex(c => c.OrderingTs <= clip.OrderingTs);
        if (idx < 0) idx = _history.Count;
        _history.Insert(idx, clip);
        _byId[clip.Id] = clip;
        SaveSoon();
    }

    public bool Remove(string id)
    {
        if (!_byId.Remove(id)) return false;
        _history.RemoveAll(c => c.Id == id);
        TryDelete(RawBlobPath(id));
        lock (_cacheLock) TryDelete(Path.Combine(_cache, id + ".bin"));
        TryDelete(TextPath(id));
        TryDelete(FormatPath(id));
        SaveSoon();
        return true;
    }

    public StoredClip? Replace(StoredClip updated)
    {
        if (!_byId.ContainsKey(updated.Id)) return null;
        var i = _history.FindIndex(c => c.Id == updated.Id);
        if (i >= 0) _history[i] = updated;
        _byId[updated.Id] = updated;
        SaveSoon();
        return updated;
    }

    /// <summary>Keeps the picture of a link where that of an image is, so that it goes with the clip (PROTOCOL.md §15.3). Null when it cannot be
    /// written.</summary>
    public StoredClip? KeepLinkPicture(StoredClip link, byte[] jpeg)
    {
        try { _vault.Write(RawBlobPath(link.Id), jpeg); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return Replace(link with { LinkPicture = Hex.Encode(System.Security.Cryptography.SHA256.HashData(jpeg)) });
    }

    /// <summary>Unpinned clips from before this moment are over their retention.</summary>
    public long KeptFrom(bool image, long now) => (image ? ImageDays : TextDays) is var days and > 0 ? now - days * Wire.DayMs : long.MinValue;

    /// <summary>Applies retention and the item cap to unpinned clips and expires tombstones.
    /// Returns the removed ids (local only: no tombstones).</summary>
    public List<string> Prune(long now)
    {
        var drop = new HashSet<string>();
        var (text, image) = (KeptFrom(image: false, now), KeptFrom(image: true, now));
        foreach (var c in _history) if (!c.Pinned && c.AgesFrom < (c.Clip.IsImage ? image : text)) drop.Add(c.Id);
        // Restored clips do not count: they would push newer ones out, or go again at once (PROTOCOL.md §14.7).
        var unpinned = _history.Where(c => !c.Pinned && c.RestoredAt is null && !drop.Contains(c.Id)).ToList();
        if (MaxItems > 0 && unpinned.Count > MaxItems)
            foreach (var c in unpinned.Skip(MaxItems)) drop.Add(c.Id);
        foreach (var id in drop) Remove(id);
        var expired = ExpireTombstones(now);
        // Clear tombstones go with their tombstones (PROTOCOL.md §12.2).
        var unmarked = State.ClearTombstones.RemoveWhere(id => !State.Tombstones.ContainsKey(id));
        if (expired || unmarked > 0) SaveSoon();
        return drop.ToList();
    }

    /// <summary>Deletions are remembered for 30 days (PROTOCOL.md §6.3), and of very many only the newest: every device lists all it has in
    /// each inventory. Returns whether any went.</summary>
    public bool ExpireTombstones(long now)
    {
        var all = State.Tombstones;
        // One from the future, as versions before 1.7 stored them, would never expire.
        foreach (var id in all.Where(t => t.Value > now).Select(t => t.Key).ToList()) all[id] = now;
        var gone = all.Where(t => t.Value < now - 30 * Wire.DayMs).Select(t => t.Key).ToList();
        if (all.Count - gone.Count > Wire.MaxTombstones)
            gone = all.OrderByDescending(t => t.Value).ThenBy(t => t.Key, StringComparer.Ordinal).Skip(Wire.MaxTombstones).Select(t => t.Key).ToList();
        foreach (var id in gone) all.Remove(id);
        return gone.Count > 0;
    }

    public void SaveSoon()
    {
        if (_saveScheduled || _disposed) return;
        _saveScheduled = true;
        _owner.After(TimeSpan.FromMilliseconds(300), () =>
        {
            _saveScheduled = false;
            WriteSnapshot(sync: false);
        });
    }

    public void SaveNow() => WriteSnapshot(sync: true);

    void WriteSnapshot(bool sync)
    {
        if (_disposed) return;
        State.Members = Members.Values.OrderBy(m => m.AddedAt).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
        var clips = new List<PersistedClip>(_history.Count);
        var sideTexts = new List<(string Path, string Text)>();
        foreach (var c in _history)
        {
            var clip = c.Clip;
            var textFile = false;
            if (clip.Text is { } t && t.Length > InlineTextLimit / 4 && System.Text.Encoding.UTF8.GetByteCount(t) > InlineTextLimit)
            {
                sideTexts.Add((TextPath(c.Id), t));
                clip = clip with { Text = null };
                textFile = true;
            }
            var formatFile = clip.HasFormats;
            if (formatFile) clip = clip with { Html = null, Rtf = null };
            clips.Add(new PersistedClip
            {
                Clip = clip, GroupId = c.GroupId, Pinned = c.Pinned, ReceivedAt = c.ReceivedAt, SrcName = c.SrcName,
                SrcPlatform = c.SrcPlatform, LocalOnly = c.LocalOnly, TextFile = textFile,
                LocalOrder = c.LocalOrder, Delivered = c.Delivered, PinTs = c.PinTs, Refused = c.Refused, FormatFile = formatFile,
                ImageText = c.ImageText, Folder = c.Folder.Length > 0 ? c.Folder : null, FolderTs = c.FolderTs, Title = c.Title, RestoredAt = c.RestoredAt,
                Renewed = c.Renewed, Keywords = c.Keywords.Length > 0 ? c.Keywords : null, KeywordsTs = c.KeywordsTs, LinkPicture = c.LinkPicture,
            });
        }
        var stateBytes = JsonSerializer.SerializeToUtf8Bytes(State, JsonOptions);
        var historyBytes = JsonSerializer.SerializeToUtf8Bytes(new PersistedHistory { Clips = clips }, JsonOptions);
        var dir = _directory;
        void Work()
        {
            foreach (var (path, text) in sideTexts)
                if (!File.Exists(path)) _vault.Write(path, System.Text.Encoding.UTF8.GetBytes(text));
            _vault.Write(Path.Combine(dir, "state.json"), stateBytes);
            _vault.Write(Path.Combine(dir, "history.json"), historyBytes);
        }
        if (sync) _io.Invoke(Work); else _io.Post(Work);
    }

    static void WriteAtomic(string path, byte[] data)
    {
        try
        {
            var tmp = path + "." + Environment.ProcessId + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        SaveNow();
        _disposed = true;
        _io.Dispose();
        try { Directory.Delete(_cache, true); } catch (IOException) { }
    }
}
