using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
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

/// <summary>A deletion that is remembered (PROTOCOL.md §6.3).</summary>
/// <param name="Back">The item was taken back: clipboards that hold it are cleared as well (§16.8).</param>
/// <param name="Clear">Recorded by applying a clear marker (§12.2). <c>inv</c> leaves these out for <c>clear1</c> peers: they apply the marker, which keeps the clips pinned
/// there.</param>
internal sealed record Tombstone(string Id, long Ts, bool Back = false, bool Clear = false);

/// <summary>A key that this device used before: of its group until a member was removed (PROTOCOL.md §16.2), or of a group it merged out of (§5.3). What a session needs of it is
/// in the secret store under its tag, so that members that were away can still be handed the current group.</summary>
/// <param name="Group">The group it is of.</param>
/// <param name="Since">When another key took its place.</param>
/// <param name="Waiting">The other members at that moment that have not been seen with a newer key. Nobody comes back into it, whatever a record says.</param>
/// <param name="Gone">Who was removed with it or since then, and has not come back with a newer one.</param>
/// <param name="Members">Of a group that was left: everybody who knows the key.</param>
internal sealed record OldKey(string Tag, string Group, long Since, List<string> Waiting, List<string> Gone, List<string>? Members = null)
{
    public const int Limit = 16;

    /// <summary>Whoever was removed knows the key and can say that it is one of those who wait, so they have to show who they are.</summary>
    [JsonIgnore]
    public bool NeedsProof => Members is null || Gone.Count > 0;

    public bool IsOver(long now) => Waiting.Count == 0 || now - Since > (NeedsProof ? Wire.KeptMs : 30 * Wire.DayMs);
}

/// <summary>What there was in place of <see cref="OldKey"/> before 1.9.</summary>
internal sealed record PreviousGroup(string Id, long MergedAt, List<string> Members, List<string> Waiting);

/// <summary>What the node keeps on the disk: <c>state.json</c>, the history and the deletions in pieces (<see cref="Pieces{T}"/>), and <c>blobs/</c> with pictures, long texts and the
/// HTML and RTF of texts, which are not held in memory. Owned by the node queue; the files are written on a background queue.</summary>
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
        public long ClipboardOrder { get; set; }
        public Dictionary<string, SyncPolicy> Policies { get; set; } = new();
        public ClearMarker? Clear { get; set; }
        public Dictionary<string, PendingPin> PendingPins { get; set; } = new();
        public Dictionary<string, PendingFolder> PendingFolders { get; set; } = new();
        public Dictionary<string, PendingKeywords> PendingKeywords { get; set; } = new();
        /// <summary>What the devices of the group get, by device (PROTOCOL.md §14.5).</summary>
        public Dictionary<string, RuleItem> Rules { get; set; } = new();
        /// <summary>Rules of folders that fill themselves, deleted ones as well, by id (PROTOCOL.md §16.4).</summary>
        public Dictionary<string, FolderRule> FolderRules { get; set; } = new();
        /// <summary>When this device installed a rotated group key (PROTOCOL.md §12.8); 0: not in this group.</summary>
        public long RekeyedAt { get; set; }
        /// <summary>Per member: when its latest session started (or it joined).</summary>
        public Dictionary<string, long> SessionAt { get; set; } = new();
        /// <summary>Keys that members which were away may still use, oldest first (PROTOCOL.md §5.3, §16.2).</summary>
        public List<OldKey> OldKeys { get; set; } = [];
        /// <summary>Members that this very device was paired with, by id, with the identity each had then, empty for none (PROTOCOL.md §16.2).</summary>
        public Dictionary<string, string> PairedHere { get; set; } = new();
        /// <summary>Members that have shown their identity here on a session with the current key. No record brings another one (§16.2).</summary>
        public HashSet<string> Shown { get; set; } = [];
        /// <summary>Members whose identity took the place of another one, and since when. Until it counts, it is no reason to give one the key.</summary>
        public Dictionary<string, long> Doubted { get; set; } = new();
        /// <summary>The tag of the key that was changed last. When the group still has it at the start, Nearclip was ended before the new one was stored.</summary>
        public string? ReplacedTag { get; set; }

        // Versions before 1.9 had these. They are read once.
        public List<PreviousGroup>? Previous { get; set; }
        public Dictionary<string, long>? Tombstones { get; set; }
        public HashSet<string>? ClearTombstones { get; set; }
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

    /// <summary>For the pieces, which are many: without what says nothing, and with letters as they are.</summary>
    static readonly JsonSerializerOptions PieceOptions = new(JsonOptions)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>A longer text has a file of its own, in UTF-8 bytes.</summary>
    const int InlineTextLimit = 32 * 1024;
    const string OldHistory = "history.json";
    static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(300), RetryDelay = TimeSpan.FromSeconds(5);

    readonly LocalVault _vault;
    readonly object _cacheLock = new();
    readonly string _cache = Path.Combine(Path.GetTempPath(), "nearclip-preview-" + Guid.NewGuid());
    readonly string _directory;
    readonly string _blobs;
    readonly SerialQueue _owner;
    readonly SerialQueue _io = new("nearclip-store-io");
    readonly Pieces<StoredClip> _clips;
    readonly Pieces<Tombstone> _tombstones;
    /// <summary>The clips, newest first.</summary>
    readonly List<StoredClip> _history = [];
    /// <summary>Codes and sensitive text, which do not stay.</summary>
    readonly HashSet<string> _expiring = [];
    byte[] _stateOnDisk = [];
    bool _saveScheduled;
    bool _disposed;

    public PersistedState State { get; }
    public Dictionary<string, MemberRecord> Members { get; set; }
    /// <summary>How many days text with links and images are kept, 0 for ever (PROTOCOL.md §14.1).</summary>
    public int TextDays { get; set; } = 30;
    public int ImageDays { get; set; } = 30;
    /// <summary>How many of each kind are kept (PROTOCOL.md §7).</summary>
    public int MaxTexts { get; set; } = Wire.MaxHistoryTexts;
    public int MaxImages { get; set; } = Wire.MaxHistoryImages;
    public long MaxBytes { get; set; } = Wire.MaxHistoryBytes;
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
        // One of a later version that names nothing this one knows.
        foreach (var id in State.FolderRules.Where(r => r.Value is null).Select(r => r.Key).ToList()) State.FolderRules.Remove(id);
        _tombstones = new(Path.Combine(directory, "tombstones"), _vault, 512, t => t.Id, _ => 80, Read<Tombstone>, things => JsonSerializer.SerializeToUtf8Bytes(things, PieceOptions));
        _clips = new(Path.Combine(directory, "history"), _vault, 64, c => c.Id, SizeOf, bytes => Read<PersistedClip>(bytes).Select(FromDisk).OfType<StoredClip>(),
            things => JsonSerializer.SerializeToUtf8Bytes(things.Select(ToDisk), PieceOptions));
        // All of them, whatever the first ones say.
        var whole = _tombstones.Load() & _clips.Load();
        TakeOldFiles();
        // Deleted, but Nearclip was ended before it was out of its piece.
        foreach (var id in _clips.All.Select(c => c.Id).Where(_tombstones.Has).ToList()) _clips.Remove(id);
        // Of those with the same time the one that came last is the newest.
        _history.AddRange(_clips.All.Reverse().OrderByDescending(c => c.OrderingTs));
        foreach (var clip in _history) Count(clip, 1);
        // Files without an item: Nearclip was ended while it restored a backup, or before it saved what had just arrived.
        if (whole)
            foreach (var path in Directory.EnumerateFiles(_blobs).ToList())
                if (Path.GetExtension(path) is ".bin" or ".txt" or ".fmt" && !_clips.Has(Path.GetFileNameWithoutExtension(path))) TryDelete(path);
    }

    /// <summary>The history and the deletions as versions before 1.9 kept them, each in one file. What is in the pieces already stays as it is there. The old files go once everything is
    /// in its new place (<see cref="Write"/>).</summary>
    void TakeOldFiles()
    {
        foreach (var (id, ts) in State.Tombstones ?? [])
            if (!_tombstones.Has(id)) _tombstones.Put(new(id, ts, Clear: State.ClearTombstones?.Contains(id) == true));
        (State.Tombstones, State.ClearTombstones) = (null, null);
        if (TryRead<PersistedHistory>(OldHistory) is not { } old) return;
        foreach (var path in Directory.EnumerateFiles(_blobs).Where(p => Path.GetExtension(p) is ".bin" or ".txt")) _vault.Protect(path);
        // The newest one came first in it.
        foreach (var clip in Enumerable.Reverse(old.Clips).Select(FromDisk).OfType<StoredClip>())
            if (!_clips.Has(clip.Id)) _clips.Put(clip);
    }

    static T[] Read<T>(byte[] piece) => JsonSerializer.Deserialize<T[]>(piece, PieceOptions) ?? [];

    T? TryRead<T>(string name) where T : class
    {
        try
        {
            var path = Path.Combine(_directory, name);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<T>(_vault.Read(path), JsonOptions);
        }
        // A file that cannot be opened now is no reason to start anew: the next snapshot would replace the group and the history.
        catch (Exception e) when (e is not (IOException or UnauthorizedAccessException or CryptographicException)) { return null; }
    }

    // ---------------------------------------------------------------- items on the disk

    static int SizeOf(StoredClip clip) => 400 + Math.Min(clip.Clip.Text?.Length ?? 0, InlineTextLimit);

    static bool HasTextFile(Clip clip) => clip.Text is { } t && t.Length > InlineTextLimit / 4 && Encoding.UTF8.GetByteCount(t) > InlineTextLimit;

    StoredClip? FromDisk(PersistedClip pc)
    {
        if (pc.Clip is not { } clip) return null;
        if (pc.TextFile)
        {
            try { clip = clip with { Text = Encoding.UTF8.GetString(_vault.Read(TextPath(clip.Id))) }; }
            catch (Exception e) when (e is IOException or CryptographicException) { return null; }
        }
        // A pin from before pins synced (1.3, no pinTs) is the oldest possible pin change: it is advertised, and a
        // later pin or unpin on another device still wins (PROTOCOL.md §12.4). So is one with a time that does not count.
        // Saved with the next change.
        var pinTs = Wire.IsTime(pc.PinTs) ? pc.PinTs : pc.Pinned && clip.IsPinnable ? 1 : 0;
        return new StoredClip(clip with { Html = null, Rtf = null }, pc.GroupId, pc.Pinned, pc.ReceivedAt, pc.SrcName, pc.SrcPlatform, pc.LocalOnly, pc.LocalOrder, pc.Delivered,
            pinTs, pc.Refused, pc.ImageText, pc.Folder ?? "", pc.FolderTs, pc.Title, pc.RestoredAt, pc.Renewed, pc.KeywordsTs, pc.LinkPicture, pc.FormatFile) { Keywords = pc.Keywords ?? [] };
    }

    /// <summary>On the background queue. A long text gets its file first.</summary>
    PersistedClip ToDisk(StoredClip c)
    {
        var textFile = HasTextFile(c.Clip);
        if (textFile && !File.Exists(TextPath(c.Id))) _vault.Write(TextPath(c.Id), Encoding.UTF8.GetBytes(c.Clip.Text!), lasting: true);
        return new PersistedClip
        {
            Clip = textFile ? c.Clip with { Text = null } : c.Clip, GroupId = c.GroupId, Pinned = c.Pinned, ReceivedAt = c.ReceivedAt, SrcName = c.SrcName,
            SrcPlatform = c.SrcPlatform, LocalOnly = c.LocalOnly, TextFile = textFile,
            LocalOrder = c.LocalOrder, Delivered = c.Delivered, PinTs = c.PinTs, Refused = c.Refused, FormatFile = c.HasFormats,
            ImageText = c.ImageText, Folder = c.Folder.Length > 0 ? c.Folder : null, FolderTs = c.FolderTs, Title = c.Title, RestoredAt = c.RestoredAt,
            Renewed = c.Renewed, Keywords = c.Keywords.Length > 0 ? c.Keywords : null, KeywordsTs = c.KeywordsTs, LinkPicture = c.LinkPicture,
        };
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

    /// <summary>Formats are written once, next to the clip (PROTOCOL.md §12.5). False: they are lost, and the text stays.</summary>
    bool WriteFormats(Clip clip)
    {
        try
        {
            _vault.Write(FormatPath(clip.Id), JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string?> { ["html"] = clip.Html, ["rtf"] = clip.Rtf }));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The clip with its HTML and RTF, for sending or copying it. For any thread.</summary>
    public Clip WithFormats(StoredClip sc)
    {
        if (!sc.HasFormats) return sc.Clip;
        try
        {
            using var doc = JsonDocument.Parse(_vault.Read(FormatPath(sc.Id)));
            return sc.Clip with { Html = WireJson.ValidHtml(WireJson.Str(doc.RootElement, "html")), Rtf = WireJson.ValidRtf(WireJson.Str(doc.RootElement, "rtf")) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { return sc.Clip; }
    }

    public byte[]? ReadBlob(string id)
    {
        try { return _vault.Read(RawBlobPath(id)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { return null; }
    }

    // ---------------------------------------------------------------- the history

    public bool Has(string id) => _clips.Has(id);
    public StoredClip? Get(string id) => _clips.Get(id);
    public bool HasBlob(string id) => File.Exists(RawBlobPath(id));

    /// <summary>The first place in the history of something with this ordering time or an older one.</summary>
    int PlaceOf(long order)
    {
        var (from, to) = (0, _history.Count);
        while (from < to)
        {
            var middle = (from + to) / 2;
            if (_history[middle].OrderingTs > order) from = middle + 1;
            else to = middle;
        }
        return from;
    }

    int IndexOf(StoredClip clip)
    {
        var i = PlaceOf(clip.OrderingTs);
        while (_history[i].Id != clip.Id) i++;
        return i;
    }

    public void Add(StoredClip clip, byte[]? blob)
    {
        if (Has(clip.Id)) return;
        if (blob is not null) _vault.Write(RawBlobPath(clip.Id), blob);
        if (clip.Clip.HasFormats) clip = clip with { HasFormats = WriteFormats(clip.Clip), Clip = clip.Clip with { Html = null, Rtf = null } };
        _clips.Put(clip);
        _history.Insert(PlaceOf(clip.OrderingTs), clip);
        Count(clip, 1);
        SaveSoon();
    }

    public bool Remove(string id) => Remove([id]).Count > 0;

    /// <summary>Takes clips out of the history, with their files. Returns those that were there.</summary>
    public List<string> Remove(IEnumerable<string> ids)
    {
        var clips = ids.Distinct().Select(Get).OfType<StoredClip>().ToList();
        if (clips.Count == 0) return [];
        if (clips is [var only]) _history.RemoveAt(IndexOf(only));
        else
        {
            var gone = clips.Select(c => c.Id).ToHashSet();
            _history.RemoveAll(c => gone.Contains(c.Id));
        }
        foreach (var clip in clips)
        {
            _clips.Remove(clip.Id);
            Count(clip, -1);
            if (clip.Clip.IsImage || clip.HasLinkPicture)
            {
                TryDelete(RawBlobPath(clip.Id));
                lock (_cacheLock) TryDelete(Path.Combine(_cache, clip.Id + ".bin"));
            }
            if (HasTextFile(clip.Clip)) TryDelete(TextPath(clip.Id));
            if (clip.HasFormats) TryDelete(FormatPath(clip.Id));
        }
        SaveSoon();
        return clips.Select(c => c.Id).ToList();
    }

    public StoredClip? Replace(StoredClip updated)
    {
        if (Get(updated.Id) is not { } old) return null;
        _history[IndexOf(old)] = updated;
        _clips.Put(updated);
        if ((old.Pinned, old.RestoredAt is null) != (updated.Pinned, updated.RestoredAt is null))
        {
            Count(old, -1);
            Count(updated, 1);
        }
        SaveSoon();
        return updated;
    }

    /// <summary>Keeps the picture of a link where that of an image is, so that it goes with the clip (PROTOCOL.md §15.3). Null when it cannot be
    /// written.</summary>
    public StoredClip? KeepLinkPicture(StoredClip link, byte[] jpeg)
    {
        try { _vault.Write(RawBlobPath(link.Id), jpeg); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        return Replace(link with { LinkPicture = Hex.Encode(SHA256.HashData(jpeg)) });
    }

    // ---------------------------------------------------------------- limits (PROTOCOL.md §7, §14.1)

    /// <summary>How much there is of what the limits are about. Pinned clips are not.</summary>
    sealed class Amount
    {
        public int Texts, Images;
        public long Bytes;
    }

    /// <summary>Restored clips count by themselves: they would push newer ones out, or go again at once (PROTOCOL.md §14.7).</summary>
    readonly Amount _usual = new(), _restored = new();

    Amount AmountOf(StoredClip clip) => clip.RestoredAt is null ? _usual : _restored;

    /// <summary>A text that is too large to sync does not push out everything else.</summary>
    static long BytesOf(StoredClip clip) => Math.Min(Encoding.UTF8.GetByteCount(clip.Clip.Text ?? ""), Wire.MaxText);

    void Count(StoredClip clip, int by)
    {
        if (by < 0) _expiring.Remove(clip.Id);
        else if (clip.ExpiresAt is not null) _expiring.Add(clip.Id);
        if (clip.Pinned) return;
        var amount = AmountOf(clip);
        if (clip.Clip.IsImage) amount.Images += by;
        else (amount.Texts, amount.Bytes) = (amount.Texts + by, amount.Bytes + by * BytesOf(clip));
    }

    /// <summary>Codes and sensitive text whose time is over.</summary>
    public List<string> Expired(long now) => _expiring.Where(id => Get(id)!.IsExpired(now)).ToList();

    /// <summary>Unpinned clips from before this moment are over their retention.</summary>
    public long KeptFrom(bool image, long now) => (image ? ImageDays : TextDays) is var days and > 0 ? now - days * Wire.DayMs : long.MinValue;

    /// <summary>Applies retention to unpinned clips and to deletions, and the limits. Returns the clips that went, on this device only: they leave no tombstones.</summary>
    public List<string> Prune(long now)
    {
        var (text, image) = (KeptFrom(image: false, now), KeptFrom(image: true, now));
        var old = Remove(_history.Where(c => !c.Pinned && c.AgesFrom < (c.Clip.IsImage ? image : text)).Select(c => c.Id).ToList());
        ExpireTombstones(now);
        return [.. old, .. Trim()];
    }

    /// <summary>The oldest unpinned clips go when there are too many. Costs nothing when there are not.</summary>
    public List<string> Trim()
    {
        var over = new List<string>();
        foreach (var amount in new[] { _usual, _restored })
        {
            var (texts, images, bytes) = (amount.Texts - MaxTexts, amount.Images - MaxImages, amount.Bytes - MaxBytes);
            for (var i = _history.Count - 1; i >= 0 && (texts > 0 || images > 0 || bytes > 0); i--)
            {
                var clip = _history[i];
                if (clip.Pinned || AmountOf(clip) != amount) continue;
                if (clip.Clip.IsImage)
                {
                    if (images-- > 0) over.Add(clip.Id);
                }
                else if (texts > 0 || bytes > 0)
                {
                    over.Add(clip.Id);
                    (texts, bytes) = (texts - 1, bytes - BytesOf(clip));
                }
            }
        }
        return Remove(over);
    }

    /// <summary>When there is no room for more of a kind: what is older than this would push out nothing and go again at once.</summary>
    public long FullFrom(bool image) => (image ? _usual.Images >= MaxImages : _usual.Texts >= MaxTexts || _usual.Bytes >= MaxBytes) &&
        _history.FindLast(c => !c.Pinned && c.RestoredAt is null && c.Clip.IsImage == image) is { } oldest ? oldest.OrderingTs : long.MinValue;

    // ---------------------------------------------------------------- deletions (PROTOCOL.md §6.3)

    public IEnumerable<Tombstone> Tombstones => _tombstones.All;
    public bool IsDeleted(string id) => _tombstones.Has(id);
    public Tombstone? DeletionOf(string id) => _tombstones.Get(id);

    /// <summary>Remembers a deletion. False: it is from so long ago that it does not count any more.</summary>
    public bool Delete(Tombstone tombstone, long now)
    {
        if (tombstone.Ts < now - Wire.KeptMs) return false;
        _tombstones.Put(tombstone);
        SaveSoon();
        return true;
    }

    /// <summary>Deletions are remembered for a year, and of very many only the newest: anybody can list millions.</summary>
    public void ExpireTombstones(long now)
    {
        var all = _tombstones.All.ToList();
        // One from the future, as versions before 1.7 stored them, would never expire.
        foreach (var t in all.Where(t => t.Ts > now)) _tombstones.Put(t with { Ts = now });
        LimitTombstones(all.Where(t => t.Ts < now - Wire.KeptMs));
    }

    /// <summary>Beyond the limit the oldest go.</summary>
    public void LimitTombstones(IEnumerable<Tombstone>? expired = null)
    {
        var gone = expired?.ToList() ?? [];
        if (_tombstones.Count - gone.Count > Wire.MaxTombstones)
            gone = _tombstones.All.OrderByDescending(t => t.Ts).ThenBy(t => t.Id, StringComparer.Ordinal).Skip(Wire.MaxTombstones).ToList();
        foreach (var t in gone) _tombstones.Remove(t.Id);
        if (gone.Count > 0) SaveSoon();
    }

    // ---------------------------------------------------------------- writing

    public void SaveSoon() => SaveIn(SaveDelay);

    void SaveIn(TimeSpan delay)
    {
        if (_saveScheduled || _disposed) return;
        _saveScheduled = true;
        _owner.After(delay, () =>
        {
            _saveScheduled = false;
            Write(sync: false);
        });
    }

    /// <summary>Returns when everything is on the disk. False: that is not possible now, and the store goes on trying.</summary>
    public bool SaveNow() => Write(sync: true);

    /// <summary>Writes what has changed. An interruption loses nothing but the last changes: what was deleted does not come back, and no file goes before what was in it is in another one.</summary>
    bool Write(bool sync)
    {
        if (_disposed) return false;
        State.Members = Members.Values.OrderBy(m => m.AddedAt).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
        var state = JsonSerializer.SerializeToUtf8Bytes(State, JsonOptions);
        List<DiskChange> changes = [.. _tombstones.TakeChanges(), .. _clips.TakeChanges()];
        if (!state.AsSpan().SequenceEqual(_stateOnDisk))
        {
            changes.Add(new(false, () => _vault.Write(Path.Combine(_directory, "state.json"), state, lasting: true), () => _stateOnDisk = []));
            _stateOnDisk = state;
        }
        bool Work()
        {
            var failed = new List<DiskChange>();
            foreach (var change in changes.OrderBy(c => c.Deletes))
            {
                if (change.Deletes && failed.Count > 0)
                {
                    failed.Add(change);
                    continue;
                }
                try { change.Do(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add(change); }
            }
            if (failed.Count == 0)
            {
                TryDelete(Path.Combine(_directory, OldHistory));
                return true;
            }
            // The disk is full, or another program has the file open.
            _owner.Post(() =>
            {
                foreach (var change in failed) change.Again();
                SaveIn(RetryDelay);
            });
            return false;
        }
        if (sync) return _io.Invoke(Work);
        _io.Post(() => Work());
        return true;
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
