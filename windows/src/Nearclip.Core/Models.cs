using System.Text;

namespace Nearclip.Core;

public static class Wire
{
    public const int MaxFrame = 17_825_792;
    public const int ChunkSize = 1_048_576;
    public const int MaxText = 4 * 1_048_576;
    public const long MaxImage = 32 * 1_048_576;
    public const long MaxCatchUpImage = 16 * 1_048_576;
    public const byte TypeJson = 0x01;
    public const byte TypeChunk = 0x02;
    public const string ServiceType = "_nearclip._tcp";
    public const int DefaultPort = 45821;
    public const long DayMs = 86_400_000;
    /// <summary><c>html</c> (UTF-8) and decoded <c>rtf</c> limit (PROTOCOL.md §12.5).</summary>
    public const int MaxFormat = 2 * 1_048_576;
    /// <summary>Sensitive text is deleted this long after its local ordering time (PROTOCOL.md §12.6).</summary>
    public const long SensitiveLifetimeMs = 600_000;
    /// <summary>A copied batch (PROTOCOL.md §12.7).</summary>
    public const int MaxBatchFiles = 20;
    public const long MaxBatchBytes = 200_000_000;
    /// <summary>Clamp for elapsed times on the wire (PROTOCOL.md §12.1).</summary>
    public const long MaxAgeMs = 30 * DayMs;
    /// <summary>The same between devices that compare the whole history (PROTOCOL.md §16.3).</summary>
    public const long MaxHistoryAgeMs = 3650 * DayMs;
    /// <summary>Deletions, the clear marker, old keys and deleted rules of folders are kept this long (PROTOCOL.md §7, §16).</summary>
    public const long KeptMs = 365 * DayMs;
    /// <summary>What a history can have besides pinned items (PROTOCOL.md §7): texts with links, UTF-8 bytes of text without its formats, and images.</summary>
    public const int MaxHistoryTexts = 10_000;
    public const long MaxHistoryBytes = 100_000_000;
    public const int MaxHistoryImages = 1_000;
    /// <summary>The latest time of a change that counts (PROTOCOL.md §0): the largest whole number every platform reads from JSON as it is.</summary>
    public const long MaxTime = (1L << 53) - 1;
    /// <summary>Deletions that are remembered (PROTOCOL.md §6.3), and members that are taken from other devices, removed ones included. More than
    /// anybody has: they are here for a device that lists millions.</summary>
    public const int MaxTombstones = 20_000;
    public const int MaxMembers = 1000;
    /// <summary>Ids in one <c>want</c> (PROTOCOL.md §6.2): Swift before 1.7 answers no more of them.</summary>
    public const int MaxWanted = 500;
    /// <summary>A link to open on another device, in UTF-8 bytes (PROTOCOL.md §13.2).</summary>
    public const int MaxOpenUrl = 8192;
    /// <summary>Text recognized in an image, in UTF-8 bytes, and items per message (PROTOCOL.md §13.4).</summary>
    public const int MaxImageText = 8192;
    public const int MaxImageTextItems = 50;
    /// <summary>A text that counts as a link, in UTF-8 bytes (PROTOCOL.md §14.3), and items per message about folders and titles
    /// (§14.3, §14.4).</summary>
    public const int MaxLink = 8192;
    public const int MaxFolderItems = 200;
    public const int MaxTitleItems = 50;
    /// <summary>Items per message about keywords (PROTOCOL.md §15.2), and the picture of a link in bytes (§15.3).</summary>
    public const int MaxKeywordItems = 200;
    public const int MaxLinkPicture = 100_000;
    /// <summary>The whole history (PROTOCOL.md §16.3): days in one list, entries in one message, and days and clips that are asked for at a time.</summary>
    public const int MaxDays = 5000;
    public const int MaxDayEntries = 1000;
    public const int DaysAtOnce = 14;
    public const int ClipsAtOnce = 1000;

    /// <summary>Whether the time of a change counts (PROTOCOL.md §0): of a pin, a folder, keywords, a rule, a deletion or a member record.</summary>
    public static bool IsTime(long ts) => ts is > 0 and <= MaxTime;
}

/// <summary>A listener endpoint (<c>{"h":"192.168.0.12","p":45821}</c>).</summary>
public sealed record Endpoint(string H, int P)
{
    public override string ToString() => H.Contains(':') ? $"[{H}]:{P}" : $"{H}:{P}";
}

/// <summary>A member of the group (PROTOCOL.md §1.1). <see cref="Key"/> is the public key of its identity as b64u (§16.2), null for one from before 1.9.</summary>
public sealed record MemberRecord(
    string Id,
    string Name,
    string Platform,
    string? Model,
    string? App,
    long AddedAt,
    long UpdatedAt,
    bool Removed,
    string? HistoryToken = null,
    string? Key = null)
{
    /// <summary>The identity goes its own way when records are merged (PROTOCOL.md §16.2): the known one stays, unless the device was paired again since, which its
    /// <see cref="AddedAt"/> says.</summary>
    internal MemberRecord KnownAs(MemberRecord? known) =>
        known?.Key is not { } key || (Key is not null && AddedAt > known.AddedAt) ? this : this with { Key = key };

    /// <summary>Whether the member has an older Nearclip than <paramref name="own"/>, such as 1.5 before 1.6. The third number
    /// does not count: the stores do not release on the same day.</summary>
    public bool HasOlderAppThan(string? own) =>
        Version.TryParse(App, out var theirs) && Version.TryParse(own, out var ours) && (theirs.Major, theirs.Minor).CompareTo((ours.Major, ours.Minor)) < 0;
}

/// <summary>Wire form of a clip (PROTOCOL.md §6.1). <see cref="Otp"/>: a verification code a phone found in a message
/// (§6.7), offered rather than copied by the devices that receive it. <see cref="Html"/> and <see cref="Rtf"/> (b64u) are
/// the same text with formatting (§12.5), <see cref="Sensitive"/> the kind of sensitive text the origin found (§12.6) and
/// <see cref="Snippet"/> marks text the user saved in the app (§12.4). <see cref="App"/> is the name of the app it was copied
/// from, and <see cref="Replaces"/> the id of the snippet this one is an edit of (§14.1).</summary>
public sealed record Clip(
    string Id,
    long Ts,
    string Src,
    string Kind,
    string? Text = null,
    string? Mime = null,
    long? Size = null,
    string? Sha = null,
    int? W = null,
    int? H = null,
    bool? Otp = null,
    string[]? Recipients = null,
    string[]? HistoryFor = null,
    bool? Receipt = null,
    string? Html = null,
    string? Rtf = null,
    string? Sensitive = null,
    bool? Snippet = null,
    string? App = null,
    string? Replaces = null)
{
    public bool IsImage => Kind == "image";
    public bool IsText => Kind == "text";
    public bool IsCode => Otp == true && IsText;
    public bool IsSensitive => IsText && Sensitive is { Length: > 0 };
    public bool IsSnippet => IsText && Snippet == true;
    /// <summary>Verification codes and sensitive text cannot be pinned (PROTOCOL.md §12.4).</summary>
    public bool IsPinnable => !IsCode && !IsSensitive;
    /// <summary>It has them with it. In the history they are only on the disk (<see cref="StoredClip.HasFormats"/>).</summary>
    internal bool HasFormats => Html is not null || Rtf is not null;
    public bool IsAddressedTo(string device) => Recipients is null || Recipients.Contains(device) || Src == device;
    /// <summary>Sent to this one device by hand: that goes there whatever its rule says (PROTOCOL.md §14.5).</summary>
    public bool IsByHandFor(string device) => Receipt == true && Recipients is [var only] && only == device;
    public bool IsExpired(long now) => IsCode && (Ts <= now - 180_000 || Ts > now + 60_000);
}

/// <summary>A clip in local history. <see cref="GroupId"/> is the group it belongs to; <see cref="LocalOnly"/> clips
/// (too large to sync) are never advertised. <see cref="PinTs"/> is the time of the last pin change (0: never, §12.4);
/// <see cref="Refused"/> the reason the recipient of a manual clip gave for not taking it (§12.3);
/// <see cref="ImageText"/> the text recognized in an image (§13.4; empty: it has none, null: not read yet).
/// <see cref="Folder"/> is the folder it belongs to while it is pinned (empty: none) and <see cref="FolderTs"/> the time that
/// changed last (0: never, §14.3), <see cref="Title"/> the title of the page behind a link (§14.4) and <see cref="RestoredAt"/>
/// when the clip came back from a backup (§14.7). <see cref="Renewed"/>: it got a new id then, because the old one was deleted.
/// <see cref="KeywordsTs"/> is the time <see cref="Keywords"/> changed last (0: never, §15.2) and <see cref="LinkPicture"/> the SHA-256 of
/// the picture of the page behind a link (§15.3; empty: the page has none, null: not known). The picture is where that of an image is.
/// <see cref="HasFormats"/>: the text has HTML or RTF. They are not in <see cref="Clip"/>, because all of them would fill the memory:
/// <see cref="NearclipNode.WithFormats"/> reads them.</summary>
public sealed record StoredClip(
    Clip Clip,
    string GroupId,
    bool Pinned,
    long ReceivedAt,
    string? SrcName,
    string? SrcPlatform,
    bool LocalOnly = false,
    long? LocalOrder = null,
    bool? Delivered = null,
    long PinTs = 0,
    string? Refused = null,
    string? ImageText = null,
    string Folder = "",
    long FolderTs = 0,
    string? Title = null,
    long? RestoredAt = null,
    bool Renewed = false,
    long KeywordsTs = 0,
    string? LinkPicture = null,
    bool HasFormats = false)
{
    /// <summary>The words the user gave it, so that the search finds it by them (§15.2).</summary>
    public string[] Keywords { get; init; } = [];

    /// <summary>When it was copied, in this device's clock. Within the times that count, whatever an older version stored.</summary>
    public long OrderingTs => Math.Clamp(LocalOrder ?? Math.Min(Clip.Ts, ReceivedAt > 0 ? ReceivedAt : Clip.Ts), 0, Wire.MaxTime);
    public string Id => Clip.Id;

    public bool HasLinkPicture => LinkPicture is { Length: > 0 };

    /// <summary>What goes with it to other devices and into a backup.</summary>
    internal ClipState State => new(PinTs > 0 ? (Pinned, PinTs) : null, FolderTs > 0 ? (Folder, FolderTs) : null, KeywordsTs > 0 ? (Keywords, KeywordsTs) : null);

    /// <summary>What retention and "Clear history" count from: a restored clip starts anew (§14.7).</summary>
    public long AgesFrom => RestoredAt ?? OrderingTs;

    /// <summary>The other devices never hear of it: too large to sync, or restored and not pinned since (§14.7).</summary>
    public bool StaysHere => LocalOnly || (RestoredAt is not null && PinTs == 0);

    /// <summary>When the clip goes away on its own: a code (§11) or sensitive text (§12.6); null for other clips.</summary>
    public long? ExpiresAt => Clip.IsCode ? Clip.Ts + 180_000 : Clip.IsSensitive ? OrderingTs + Wire.SensitiveLifetimeMs : null;

    public bool IsExpired(long now) => Clip.IsExpired(now) || (Clip.IsSensitive && OrderingTs + Wire.SensitiveLifetimeMs <= now);
}

/// <param name="Back">Of a deletion: the item was taken back (PROTOCOL.md §16.8).</param>
public sealed record IdTs(string Id, long Ts, bool Back = false);

/// <summary>An entry of <c>inv.clips</c>: <see cref="AgeMs"/> for <c>clear1</c> peers (§12.2), pin state for <c>pin1</c> peers (§12.4),
/// <see cref="Read"/> (<c>txt</c>) for <c>imgtext1</c> peers: the image was read, and whether it has a text (§13.4), <see cref="Image"/>
/// (<c>k</c>): it is an image (§14.1), the folder for <c>folder1</c> peers (§14.3), <see cref="Titled"/> (<c>ttl</c>) for
/// <c>title1</c> peers: the link has a title (§14.4), the keywords for <c>keyword1</c> peers (§15.2) and <see cref="Pictured"/>
/// (<c>pic</c>) for <c>linkpic1</c> peers: the link has a picture (§15.3).</summary>
public sealed record InvEntry(string Id, long Ts, long? AgeMs = null, bool? Pinned = null, long? PinTs = null, bool? Read = null, bool? Image = null,
    string? Folder = null, long? FolderTs = null, bool? Titled = null, string[]? Words = null, long? WordsTs = null, bool? Pictured = null);

/// <summary>Local storage shown in Settings (PROTOCOL.md §12.9).</summary>
public sealed record StorageUsage(int Files, long FileBytes, int Images, long ImageBytes);

/// <summary>A copied batch offered to other computers (PROTOCOL.md §12.7): its id and the transfer ids of its offers.</summary>
public sealed record CopiedBatch(string Batch, IReadOnlyList<string> Ids);

/// <summary>A battery level, 0–100 (PROTOCOL.md §13.3).</summary>
public sealed record BatteryStatus(int Level, bool Charging);

/// <summary>What became of a link another device was asked to open (PROTOCOL.md §13.2). <see cref="Tap"/>: its user has to
/// tap a notification first.</summary>
public enum OpenResult { Opened, Tap, Refused, Failed }

/// <summary>What a connection check found (PROTOCOL.md §13.6).</summary>
public enum MemberState
{
    Connected,
    /// <summary>Follows by itself when it connects: into another group (§5.3), or with a new key (§16.2).</summary>
    Waiting,
    /// <summary>Has to be paired again.</summary>
    Pairing,
    /// <summary>DNS-SD shows it, but no connection opens.</summary>
    Blocked,
    /// <summary>Nothing answers at any known address.</summary>
    Missing,
}

public sealed record MemberCheck(string Id, MemberState State, PeerRoute? Route = null);

public sealed record NearbyDevice(string Id, string Name, string Platform, bool PairingMode);

/// <param name="Waiting">Merging: names of this group's members that are away and follow when they reconnect
/// (PROTOCOL.md §5.3).</param>
public sealed record PairPrompt(string PeerId, string Name, string Platform, string Code, bool Merge = false, IReadOnlyList<string>? Waiting = null);

/// <summary><c>nearclip://pair?…</c> (PROTOCOL.md §5.1), or the same behind the address of a page (§16.9).</summary>
public sealed record PairingInvite(string InviterId, string Name, string Platform, IReadOnlyList<string> Hosts, int Port, byte[] Secret)
{
    /// <summary>It offers the app to a phone that has none. What stands behind the # reaches no server.</summary>
    const string Page = "https://ivlis-studio.github.io/nearclip/pair/";
    static readonly string[] Starts = ["nearclip://pair?", "nearclip://pair/?", Page + "#", Page[..^1] + "#"];
    static readonly string[] Fields = ["v", "id", "nm", "pf", "h", "p", "s"];

    static string Enc(string s) => Uri.EscapeDataString(s);

    public string ToUri()
    {
        var sb = new StringBuilder("nearclip://pair?v=1");
        sb.Append("&id=").Append(Enc(InviterId));
        sb.Append("&nm=").Append(Enc(Name));
        sb.Append("&pf=").Append(Enc(Platform));
        sb.Append("&h=").Append(string.Join(",", Hosts.Select(Enc)));
        sb.Append("&p=").Append(Port);
        sb.Append("&s=").Append(B64u.Encode(Secret));
        return sb.ToString();
    }

    /// <summary>The content of the QR code for a pairing address.</summary>
    public static string LinkTo(string uri) => Page + "#" + uri[(uri.IndexOf('?') + 1)..];

    /// <summary>The fields of what was scanned or opened, in either form. Null when it is no pairing address (reference: read_pairing_link in spec/devices.py).</summary>
    public static IReadOnlyDictionary<string, string>? ReadLink(string? text)
    {
        var link = (text ?? "").Trim(TextTools.LineSpace);
        if (Array.Find(Starts, s => link.StartsWith(s, StringComparison.OrdinalIgnoreCase)) is not { } start) return null;
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in link[start.Length..].Split('&'))
        {
            var equals = part.IndexOf('=');
            var name = equals < 0 ? part : part[..equals];
            if (Fields.Contains(name)) fields[name] = equals < 0 ? "" : Uri.UnescapeDataString(part[(equals + 1)..]);
        }
        return fields;
    }

    /// <summary>Parses a pairing link. Returns null when it is not a valid v1 link.</summary>
    public static PairingInvite? TryParse(string? uri)
    {
        if (ReadLink(uri) is not { } q) return null;
        if (!q.TryGetValue("v", out var ver) || ver != "1") return null;
        if (!q.TryGetValue("id", out var id) || string.IsNullOrWhiteSpace(id)) return null;
        if (!q.TryGetValue("p", out var ps) || !int.TryParse(ps, out var port) || port is < 1 or > 65535) return null;
        var secret = B64u.Decode(q.GetValueOrDefault("s"));
        if (secret is null || secret.Length < 16) return null;
        var hosts = (q.GetValueOrDefault("h") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return new PairingInvite(Ids.Norm(id), q.GetValueOrDefault("nm") ?? "", q.GetValueOrDefault("pf") ?? "", hosts, port, secret);
    }
}

public sealed record PairingTicket(PairingInvite Invite, DateTimeOffset ExpiresAt)
{
    public string Uri => Invite.ToUri();
    /// <summary>What the QR code says (PROTOCOL.md §16.9).</summary>
    public string Link => PairingInvite.LinkTo(Uri);
}

/// <summary>Everything the engine reports. Delivered in order on the node's event thread.</summary>
public abstract record NodeEvent
{
    public sealed record Ready(int Port, string GroupId, string GroupTag) : NodeEvent;
    public sealed record TicketCreated(PairingTicket Ticket) : NodeEvent;
    public sealed record TicketExpired : NodeEvent;
    /// <summary>Joiner side of code pairing: show this code and wait.</summary>
    public sealed record PairCode(string Code, string PeerName, string PeerPlatform, bool ConfirmOffer = false, bool Merge = false) : NodeEvent;
    /// <summary>Inviter side of code pairing: ask the user.</summary>
    public sealed record PairPromptShown(PairPrompt Prompt) : NodeEvent;
    public sealed record PairPromptDismissed : NodeEvent;
    public sealed record Paired(string GroupId, string PeerId, string PeerName, string PeerPlatform, bool Joined) : NodeEvent;
    public sealed record PairFailed(string Reason, string? PeerName) : NodeEvent;
    public sealed record PeerUp(MemberRecord Member, PeerRoute Route = PeerRoute.Lan) : NodeEvent;
    public sealed record PeerDown(string Id) : NodeEvent;
    /// <summary>A connected device told its battery level; null: it is no longer known (PROTOCOL.md §13.3).</summary>
    public sealed record PeerStatus(string Id, BatteryStatus? Battery) : NodeEvent;
    /// <summary>A device asks to open a link here (PROTOCOL.md §13.2). The app answers with <see cref="NearclipNode.AnswerOpen"/>.</summary>
    public sealed record OpenRequest(string Id, string Url, string From) : NodeEvent;
    /// <summary><paramref name="Local"/>: produced on this device. <paramref name="Apply"/>: a live clip from another device
    /// that is newer than anything copied here, i.e. it should go to the system clipboard.</summary>
    public sealed record ClipAdded(StoredClip Clip, bool Live, bool Apply, bool Local) : NodeEvent;
    public sealed record FileTransfersChanged : NodeEvent;
    /// <summary>A file another device sent arrived. The files of a copied batch are reported together, by <see cref="BatchCompleted"/>.</summary>
    public sealed record FileReceived(FileTransfer File) : NodeEvent;
    /// <summary>Progress of a live image from another device (PROTOCOL.md §6.6).</summary>
    public sealed record TransferChanged(IncomingTransfer Transfer) : NodeEvent;
    public sealed record ClipsDeleted(IReadOnlyList<string> Ids) : NodeEvent;
    /// <summary>These items were taken back, here or on another device (PROTOCOL.md §16.8). A clipboard that still holds one of them is cleared, also when the history has it no
    /// more.</summary>
    public sealed record TakenBack(IReadOnlyList<string> Ids) : NodeEvent;
    /// <summary>Clips of the history of another device (PROTOCOL.md §16.3), many at a time. They are neither new nor for the clipboard.</summary>
    public sealed record HistoryAdded(IReadOnlyList<StoredClip> Clips) : NodeEvent;
    /// <summary>The whole history of a device comes in (PROTOCOL.md §16.3).</summary>
    /// <param name="Total">As far as it is known.</param>
    /// <param name="Done">Nothing more comes now.</param>
    public sealed record HistoryProgress(string Peer, int Received, int Total, bool Done) : NodeEvent;
    public sealed record ClipUpdated(StoredClip Clip) : NodeEvent;
    /// <summary>These clips are in another folder now, or in none, by a change here or on another device (PROTOCOL.md §14.3).</summary>
    public sealed record FoldersChanged(IReadOnlyList<StoredClip> Clips) : NodeEvent;
    /// <summary>These links have a title now (PROTOCOL.md §14.4).</summary>
    public sealed record TitlesStored(IReadOnlyList<StoredClip> Clips) : NodeEvent;
    /// <summary>These clips have other keywords now, by a change here or on another device (PROTOCOL.md §15.2).</summary>
    public sealed record KeywordsChanged(IReadOnlyList<StoredClip> Clips) : NodeEvent;
    /// <summary>This link has a picture now (PROTOCOL.md §15.3).</summary>
    public sealed record LinkPictureStored(StoredClip Clip) : NodeEvent;
    /// <summary>What the devices of the group get changed: the rules of all of them (PROTOCOL.md §14.5).</summary>
    public sealed record RulesChanged(IReadOnlyList<RuleItem> Rules) : NodeEvent;
    /// <summary>The rules of folders that fill themselves changed (PROTOCOL.md §16.4).</summary>
    public sealed record FolderRulesChanged(IReadOnlyList<FolderRule> Rules) : NodeEvent;
    /// <summary>A backup was restored (PROTOCOL.md §14.7). The new and newly pinned clips are not reported one by one: read the
    /// history again.</summary>
    public sealed record Restored(RestoreResult Result) : NodeEvent;
    /// <summary>A clip made on this device went out to <paramref name="Devices"/> connected devices.</summary>
    public sealed record Sent(string ClipId, int Devices) : NodeEvent;
    /// <param name="Repair">Members that need pairing again (<c>rekey</c> or <c>mismatch</c>, PROTOCOL.md §12.8).</param>
    /// <param name="Waiting">Members that follow by themselves when they connect (§5.3, §16.2).</param>
    public sealed record MembersChanged(IReadOnlyList<MemberRecord> Members, IReadOnlyDictionary<string, string> Repair, IReadOnlySet<string> Waiting) : NodeEvent;
    /// <summary>Every file of a batch copied on <paramref name="From"/> arrived (PROTOCOL.md §12.7). <paramref name="Apply"/>:
    /// the copy is newer than the last clipboard action here, so a computer puts the files on its clipboard.</summary>
    public sealed record BatchCompleted(string Batch, string From, bool Apply, IReadOnlyList<FileTransfer> Files) : NodeEvent;
    public sealed record NearbyChanged(IReadOnlyList<NearbyDevice> Nearby) : NodeEvent;
    public sealed record Left(string Reason) : NodeEvent;
    public sealed record TooLarge(string Kind) : NodeEvent;
    public sealed record PausedChanged(bool Paused) : NodeEvent;
    /// <summary>The embedded Tailscale node changed state (remote connection).</summary>
    public sealed record TailnetChanged(TailnetStatus Status) : NodeEvent;
    public sealed record Log(string Message) : NodeEvent;
}

public enum TransferState
{
    /// <summary>Announced: the other device is still encoding the image (<c>Total</c> is 0).</summary>
    Preparing,
    Receiving,
    /// <summary>Ended without the clip: <c>Reason</c> is cancelled, disconnected, corrupt or timeout.</summary>
    Failed,
}

/// <summary>A live image arriving from another device (PROTOCOL.md §6.6), for progress UI. A transfer ends with the clip's
/// <see cref="NodeEvent.ClipAdded"/> or with <see cref="TransferState.Failed"/>.</summary>
/// <param name="Id">Id of the clip being transferred.</param>
/// <param name="From">The device the image was copied on.</param>
public sealed record IncomingTransfer(string Id, string From, TransferState State, long Received, long Total, string? Reason = null)
{
    /// <summary>0…1, or null while the size is unknown.</summary>
    public double? Fraction => Total > 0 ? Math.Min(1.0, (double)Received / Total) : null;

    public string StateName => State switch
    {
        TransferState.Preparing => "preparing",
        TransferState.Receiving => "receiving",
        _ => "failed",
    };
}

public sealed record NodeSnapshot(
    string DeviceId,
    string DeviceName,
    string Platform,
    string GroupId,
    string GroupTag,
    IReadOnlyList<MemberRecord> Members,
    IReadOnlySet<string> Online,
    IReadOnlyDictionary<string, long> LastSeen,
    IReadOnlyList<StoredClip> History,
    IReadOnlyList<NearbyDevice> Nearby,
    int Port,
    bool Paused,
    bool PairingMode,
    IReadOnlyList<string> Addresses,
    /// <summary>Route of every connected member.</summary>
    IReadOnlyDictionary<string, PeerRoute> Routes,
    bool RemoteEnabled,
    TailnetStatus Tailnet,
    /// <summary>Members that need pairing again: <c>rekey</c> or <c>mismatch</c> (PROTOCOL.md §12.8).</summary>
    IReadOnlyDictionary<string, string> Repair,
    /// <summary>Battery levels of connected members (PROTOCOL.md §13.3).</summary>
    IReadOnlyDictionary<string, BatteryStatus> Batteries,
    /// <summary>Members that follow into the current group, or get its current key, the next time they connect (PROTOCOL.md §5.3, §16.2).</summary>
    IReadOnlySet<string> Waiting,
    /// <summary>What the devices of the group get (PROTOCOL.md §14.5).</summary>
    IReadOnlyList<RuleItem> Rules,
    /// <summary>The rules of folders that fill themselves (PROTOCOL.md §16.4).</summary>
    IReadOnlyList<FolderRule> FolderRules);
