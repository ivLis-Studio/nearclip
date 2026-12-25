using Microsoft.UI.Dispatching;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

internal enum JoinPhase { Idle, Connecting, Confirm, ConfirmOffer, Success, Failed }

internal sealed record JoinState(JoinPhase Phase, string Name = "", string Code = "", string Reason = "", bool Merge = false)
{
    public static readonly JoinState Idle = new(JoinPhase.Idle);
    public bool IsBusy => Phase is JoinPhase.Connecting or JoinPhase.Confirm or JoinPhase.ConfirmOffer;
}

internal enum NoticeTone { Info, Success, Warning }

internal sealed record Notice(string Text, NoticeTone Tone);

[Flags]
internal enum ModelChange
{
    None = 0, History = 1, Members = 2, Online = 4, Nearby = 8, Ticket = 16, Join = 32, Prompt = 64, Notice = 128,
    Settings = 256, Network = 512, Identity = 1024, Remote = 2048, Transfers = 4096, Battery = 8192,
    /// <summary>Text recognized or a QR code found in an image: only search and the item's own view show it.</summary>
    ImageText = 16384,
    All = 0x7FFF,
}

/// <summary>The UI-facing state of the engine (port of apple/Shared/AppModel.swift). UI thread only.</summary>
internal sealed partial class AppModel
{
    readonly NearclipNode _node;
    readonly DispatcherQueue _ui;
    readonly DispatcherQueueTimer _noticeTimer;
    int _ticketDemand;

    public AppSettings Settings { get; }
    public NearclipNode Node => _node;
    public event Action<ModelChange>? Changed;

    /// <summary>Writes a clip to the system clipboard (marked so it is not picked up again). False when nothing was
    /// written because the clipboard already holds the same content; the last argument writes it even then.</summary>
    public Func<Clip, byte[]?, bool, Task<bool>>? WriteClipboard { get; set; }
    /// <summary>Whether the last write replaced something Nearclip had read or written itself (DESIGN.md §8.3).</summary>
    public Func<bool>? ReplacedKnownContent { get; set; }
    /// <summary>Writes a received copied batch to the clipboard as files (PROTOCOL.md §12.7).</summary>
    public Func<string, IReadOnlyList<string>, bool>? WriteFiles { get; set; }
    /// <summary>A live clip from another device was written to the clipboard.</summary>
    public Action<StoredClip>? OnReceive { get; set; }
    public Action<PairPrompt>? OnPairPrompt { get; set; }
    /// <summary>Something was sent or received (tray pulse).</summary>
    public Action? OnActivity { get; set; }
    public Action<string, bool>? OnPaired { get; set; }
    /// <summary>The live image shown as "Receiving…" changed (null: none). See <see cref="ShownTransfer"/>.</summary>
    public Action<IncomingTransfer?>? OnShownTransfer { get; set; }
    /// <summary>A shown transfer arrived but was not copied to the clipboard (auto-copy off, or an older clip).</summary>
    public Action<StoredClip>? OnReceivedQuietly { get; set; }
    /// <summary>A shown transfer ended without the image (the sender cancelling it is not reported).</summary>
    public Action<IncomingTransfer>? OnTransferFailed { get; set; }
    /// <summary>A verification code from another device's messages (PROTOCOL.md §6.7), to offer with "Copy it?".
    /// Codes are never copied on their own.</summary>
    public Action<StoredClip>? OnCode { get; set; }
    readonly HashSet<string> _offeredCodes = [];
    /// <summary>Opens a web link in the default browser. False when Windows could not.</summary>
    public Func<Uri, Task<bool>>? OpenLink { get; set; }
    /// <summary>A link another device sent was opened: the id of the device and the link.</summary>
    public Action<string, Uri>? OnLinkOpened { get; set; }

    public string DeviceId { get; }
    public string DeviceName { get; private set; } = "";
    string _groupId = "";
    public string Platform { get; }
    public List<MemberRecord> Members { get; private set; } = [];
    public HashSet<string> Online { get; private set; } = [];
    public Dictionary<string, long> LastSeen { get; private set; } = [];
    public List<StoredClip> History { get; private set; } = [];
    public IReadOnlyList<FileTransfer> FileTransfers { get; private set; } = [];
    public List<ClipItem> Items { get; private set; } = [];
    /// <summary>Members that need pairing again: <c>rekey</c> or <c>mismatch</c> (PROTOCOL.md §12.8).</summary>
    public Dictionary<string, string> Repair { get; private set; } = [];
    /// <summary>Sensitive items the user chose to show (until the history closes).</summary>
    readonly HashSet<string> _revealed = [];
    /// <summary><see cref="ContentKey.Of"/> per clip id, so history rows of the same content group cheaply.</summary>
    readonly Dictionary<string, string?> _keys = new();
    public List<NearbyDevice> Nearby { get; private set; } = [];
    public int Port { get; private set; }
    public List<string> Addresses { get; private set; } = [];
    public PairingTicket? Ticket { get; private set; }
    public PairPrompt? PairPrompt { get; private set; }
    public JoinState Join { get; private set; } = JoinState.Idle;
    public Notice? Notice { get; private set; }
    public string? JustJoined { get; private set; }
    /// <summary>Route of every connected device (same network / remote).</summary>
    public Dictionary<string, PeerRoute> Routes { get; private set; } = [];
    /// <summary>Battery levels of connected devices (PROTOCOL.md §13.3).</summary>
    public Dictionary<string, BatteryStatus> Batteries { get; private set; } = [];
    /// <summary>The embedded Tailscale node (remote connection).</summary>
    public TailnetStatus Tailnet { get; private set; } = TailnetStatus.Off;
    /// <summary>The Tailscale sign-in page was opened and the node is not running yet.</summary>
    public bool TailnetSigningIn { get; private set; }
    /// <summary>A live image on its way from another device (PROTOCOL.md §6.6): the newest transfer still running 0.3 s
    /// after it started, so quick ones go straight to "Copied from …".</summary>
    public IncomingTransfer? ShownTransfer { get; private set; }
    readonly Dictionary<string, IncomingTransfer> _transfers = new();
    readonly List<string> _transferOrder = new();
    readonly HashSet<string> _visibleTransfers = new();
    /// <summary>When copied files last went from this PC to the other computers, or a received batch onto this PC's
    /// clipboard (PROTOCOL.md §12.7). Batches are not in history, but they replace the newest clip on clipboards.</summary>
    long _filesAt;

    /// <param name="secrets">Keeps what the QR codes in images say.</param>
    public AppModel(NearclipNode node, AppSettings settings, DispatcherQueue ui, ISecretStore secrets)
    {
        _node = node;
        _ui = ui;
        Settings = settings;
        _noticeTimer = ui.CreateTimer();
        _noticeTimer.Interval = TimeSpan.FromSeconds(3.5);
        _noticeTimer.IsRepeating = false;
        _noticeTimer.Tick += (_, _) => { Notice = null; Raise(ModelChange.Notice); };
        _replacedTimer = ui.CreateTimer();
        _replacedTimer.Interval = TimeSpan.FromMinutes(2);
        _replacedTimer.IsRepeating = false;
        _replacedTimer.Tick += (_, _) => SetClipboard(_onClipboard);
        _pauseTimer = ui.CreateTimer();
        _pauseTimer.IsRepeating = false;
        _pauseTimer.Tick += (_, _) => CheckPause();
        _undoTimer = ui.CreateTimer();
        _undoTimer.Interval = TimeSpan.FromSeconds(5);
        _undoTimer.IsRepeating = false;
        _undoTimer.Tick += (_, _) => CommitDeletion();
        ImageReader = new ImageTextReader(node);
        QrCodes = new QrCodeReader(node, secrets);
        QrCodes.Found += () => _ui.TryEnqueue(() => Raise(ModelChange.ImageText));
        TitleReader = new LinkTitleReader(LinkTitleReader.NewHandler(), () => Format.AcceptedLanguages);
        var snap = node.Snapshot();
        DeviceId = snap.DeviceId;
        Platform = snap.Platform;
        Apply(snap);
        CheckPause();
        node.Event += e => _ui.TryEnqueue(() => Handle(e));
    }

    public void Start()
    {
        _node.SetRetention(RetentionText, RetentionImages);
        _node.SetSyncImages(Settings.SyncImages);
        _node.SetAutoReceiveCopiedFiles(Settings.ReceiveCopiedFiles);
        _node.SetAutoReceive(Settings.ReceiveWifi, Settings.ReceiveMetered);
        _node.SetOpensLinks(Settings.OpenLinks);
        _node.SetRemovesPhotoLocation(Settings.RemovePhotoLocation);
        _node.SetReadsImageText(Settings.SearchImages);
        _node.SetPaused(Settings.Paused);
        _node.SetRemoteEnabled(Settings.RemoteEnabled);
        _node.Start();
        _ = NameFilesFolderAsync();
        // Plaintext copies from earlier runs: clipboard exports older than a day, calendar files, and every drag-out copy
        // (no drop is running before the app is).
        _ = Task.Run(() =>
        {
            CleanClipboardFolder();
            DeleteFolder(CalendarFolder());
            DeleteFolder(DragRoot());
            SharedContent.DeleteOld();
        });
    }

    public void Refresh()
    {
        Apply(_node.Snapshot());
        Raise(ModelChange.All);
    }

    void Apply(NodeSnapshot snap)
    {
        FileTransfers = _node.FileTransfers();
        DeviceName = snap.DeviceName;
        _groupId = snap.GroupId;
        Members = snap.Members.ToList();
        Online = snap.Online.ToHashSet();
        LastSeen = snap.LastSeen.ToDictionary();
        History = snap.History.ToList();
        Nearby = snap.Nearby.ToList();
        Port = snap.Port;
        Addresses = snap.Addresses.ToList();
        Routes = snap.Routes.ToDictionary();
        Batteries = snap.Batteries.ToDictionary();
        Tailnet = snap.Tailnet;
        Repair = snap.Repair.ToDictionary();
        Rules = snap.Rules.ToDictionary(r => r.Device, r => r.Rule);
        RebuildItems();
    }

    void Raise(ModelChange change) => Changed?.Invoke(change);

    // ------------------------------------------------------------------ derived

    public MemberRecord? Me => Members.FirstOrDefault(m => m.Id == DeviceId);
    public IEnumerable<MemberRecord> OtherMembers => Members.Where(m => !m.Removed && m.Id != DeviceId);
    public int ConnectedCount => OtherMembers.Count(m => Online.Contains(m.Id));
    public bool IsOnline(string id) => Online.Contains(id);
    public string ThisDeviceLabel => Loc.S("ThisPC");

    public PeerRoute? Route(string id) => Online.Contains(id) && Routes.TryGetValue(id, out var r) ? r : null;

    /// <summary>"Connected · Same network" / "Connected · Remote" (DESIGN.md §4.7).</summary>
    public string ConnectionText(string id)
    {
        if (!Online.Contains(id)) return Format.LastSeen(LastSeen.TryGetValue(id, out var seen) ? seen : null);
        return Route(id) switch
        {
            PeerRoute.Remote => Loc.S("Connected_Remote"),
            PeerRoute.Lan => Loc.S("Connected_SameNetwork"),
            _ => Loc.S("Connected"),
        };
    }

    // ------------------------------------------------------------------ remote connection

    public bool RemoteAvailable => _node.TailnetAvailable;

    /// <summary>Remote connection is off and a device is out of reach: suggest turning it on.</summary>
    public bool SuggestsRemote => RemoteAvailable && !Settings.RemoteEnabled && OtherMembers.Any(m => !Online.Contains(m.Id));

    public void SetRemoteEnabled(bool on)
    {
        Settings.RemoteEnabled = on;
        SaveSettings();
        _node.SetRemoteEnabled(on);
        if (!on)
        {
            Tailnet = TailnetStatus.Off;
            TailnetSigningIn = false;
        }
        Raise(ModelChange.Remote);
    }

    /// <summary>Opens Tailscale's sign-in page in the default browser (asks the node for one first when needed).</summary>
    public async Task SignInToTailscaleAsync()
    {
        TailnetSigningIn = true;
        Raise(ModelChange.Remote);
        var url = Tailnet.AuthUrl;
        if (url is null)
        {
            var st = await _node.TailnetLoginAsync();
            Tailnet = st;
            url = st.AuthUrl;
        }
        if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            try { await Windows.System.Launcher.LaunchUriAsync(uri); } catch (Exception e) { Log.Write("open sign-in page failed: " + e.Message); }
        }
        else
        {
            TailnetSigningIn = false;
        }
        Raise(ModelChange.Remote);
    }

    public void SignOutOfTailscale()
    {
        TailnetSigningIn = false;
        _node.TailnetLogout();
        Raise(ModelChange.Remote);
    }

    /// <summary>Restarts the node after an error.</summary>
    public void RetryRemote()
    {
        _node.SetRemoteEnabled(false);
        _node.SetRemoteEnabled(true);
    }

    public string StatusLine
    {
        get
        {
            if (Settings.Paused) return PausedText;
            if (!OtherMembers.Any()) return Loc.S("Status_NoDevices");
            var n = ConnectedCount;
            if (n == 0) return Loc.S("Status_Waiting");
            return n == 1 ? Loc.S("Status_Connected1") : Loc.F("Status_ConnectedN", n);
        }
    }

    public string SourceName(StoredClip sc)
    {
        if (sc.Clip.Src == DeviceId) return ThisDeviceLabel;
        var m = Members.FirstOrDefault(x => x.Id == sc.Clip.Src);
        if (m is { Name.Length: > 0 }) return m.Name;
        return sc.SrcName ?? Loc.S("AnotherDevice");
    }

    public string SourceGlyph(StoredClip sc)
    {
        if (sc.Clip.Src == DeviceId) return Format.PlatformGlyph(Platform, Me?.Model);
        var m = Members.FirstOrDefault(x => x.Id == sc.Clip.Src);
        return Format.PlatformGlyph(m?.Platform ?? sc.SrcPlatform ?? "", m?.Model);
    }

    /// <summary>Name and glyph of the device an image is coming from.</summary>
    public string DeviceNameOf(string id) =>
        Members.FirstOrDefault(x => x.Id == id) is { Name.Length: > 0 } m ? m.Name : Loc.S("AnotherDevice");

    public string DeviceGlyphOf(string id)
    {
        var m = Members.FirstOrDefault(x => x.Id == id);
        return Format.PlatformGlyph(m?.Platform ?? "", m?.Model);
    }

    public List<ClipItem> Filtered(HistoryFilter filter, string query, HistoryScope scope)
    {
        var q = query.Trim();
        return Items.Where(item =>
        {
            if (!item.Matches(filter) || !scope.Contains(item.Clip)) return false;
            item.Found = null;
            if (q.Length == 0) return true;
            // The matching line shows in place of the image's size (DESIGN.md §8.6).
            if (Settings.SearchImages && item.Kind == ClipKind.Image && item.Clip.ImageText is { } text)
                item.Found = RecognizedText.Find(text, q);
            if (item.Found is not null) return true;
            // Masked items match by what they show, so searching cannot reveal them.
            var shown = IsMasked(item) ? Format.SensitiveTitle(item.Clip.Clip) : item.Text;
            return Says(shown) || Says(SourceName(item.Clip)) || Says(item.Clip.Clip.App) || Says(item.Title) || Says(item.Folder) ||
                (item.Kind == ClipKind.Image && Says(Loc.Raw("Kind_Image")));
        }).ToList();

        bool Says(string? text) => text?.Contains(q, StringComparison.CurrentCultureIgnoreCase) == true;
    }

    void RebuildItems()
    {
        var index = new Dictionary<string, ClipItem>();
        var output = new List<ClipItem>(History.Count);
        if (_keys.Count > History.Count * 2 + 64) _keys.Clear();
        foreach (var sc in History)
        {
            if (_deleting.Contains(sc.Id)) continue;
            var key = KeyOf(sc) ?? sc.Id;
            var recipient = sc.GroupId == _groupId && sc.Clip.Src == DeviceId && sc.Clip.Receipt == true &&
                sc.Clip.Recipients is [var target] ? target : null;
            if (index.TryGetValue(key, out var existing))
            {
                existing.Ids.Add(sc.Id);
                if (recipient is not null) existing.Receipts.TryAdd(recipient, sc);
                if (sc.Pinned) existing.Pinned = true;
                if (existing.Folder.Length == 0) existing.Folder = FolderOf(sc);
                continue;
            }
            var item = new ClipItem { Clip = sc, Pinned = sc.Pinned, Folder = FolderOf(sc) };
            item.Ids.Add(sc.Id);
            if (recipient is not null) item.Receipts[recipient] = sc;
            index[key] = item;
            output.Add(item);
        }
        Items = output;
    }

    string? KeyOf(StoredClip sc)
    {
        if (!_keys.TryGetValue(sc.Id, out var key)) _keys[sc.Id] = key = ContentKey.Of(sc.Clip);
        return key;
    }

    /// <summary>The newest clip in history when it holds the same content and is recent: it is on the other devices
    /// already, so copying it again here (or another sync app putting it back) is not a new clip (DESIGN.md §4.3). Copied
    /// files this PC sent or put on its clipboard since then replaced it there (PROTOCOL.md §12.7): then it is new again.</summary>
    StoredClip? NewestIf(string key)
    {
        // One that is about to be deleted does not come back with the same copy: that is a new one.
        var newest = History.FirstOrDefault(c => !c.StaysHere && !_deleting.Contains(c.Id));
        return newest is not null && Clock.NowMs() - newest.ReceivedAt < 10 * 60_000 && _filesAt <= newest.ReceivedAt && KeyOf(newest) == key ? newest : null;
    }

    public bool SendTo(ClipItem item, string peer)
    {
        var clip = Filled(item.Clip.Clip);
        var policy = _node.PolicyFor(peer);
        if (Settings.Paused || item.Clip.LocalOnly || clip.IsCode || !policy.Permits(clip, true) ||
            _node.SupportsTargeting(peer) == false)
        {
            Show(Loc.S("Files_Error"), NoticeTone.Warning);
            return false;
        }
        var sent = clip.Text is { } text
            ? _node.SendText(text, recipient: peer, requestReceipt: true, html: clip.Html, rtf: B64u.Decode(clip.Rtf), detectSensitive: Settings.DetectSensitive, app: clip.App) :
            Settings.SyncImages && _node.ReadBlob(clip.Id) is { } data
                ? _node.SendImage(data, clip.Mime ?? "image/png", clip.W, clip.H, recipient: peer, requestReceipt: true, app: clip.App)
                : null;
        Show(Loc.S(sent is null ? "Files_Error" : "Files_Queued"), sent is null ? NoticeTone.Warning : NoticeTone.Info);
        return sent is not null;
    }

    // ------------------------------------------------------------------ clip actions

    public string ReceiptStatus(StoredClip sc, string peer)
    {
        var name = DeviceNameOf(peer);
        if (sc.Delivered == true) return Loc.F("Clip_ReceivedBy", name);
        // The recipient's reason for not taking it (PROTOCOL.md §12.3).
        if (sc.Refused is { } reason)
            return reason switch
            {
                "policy" => Loc.F("Refused_Policy", name),
                "images" => Loc.F("Refused_Images", name),
                _ => Loc.F("Refused_Other", name),
            };
        if (IsOnline(peer) && _node.SupportsClipReceipts(peer) == false) return Loc.F("Clip_ReceiptUnavailable", name);
        return Loc.F("Clip_WaitingFor", name);
    }

    public bool CanRetryClip(StoredClip sc, string peer) =>
        sc.Delivered != true && !Settings.Paused && IsOnline(peer) && _node.SupportsClipReceipts(peer) == true;

    public void RetryClip(StoredClip sc)
    {
        if (!_node.RetryClip(sc.Id)) Show(Loc.S("Clip_RetryFailed"), NoticeTone.Warning);
    }

    /// <summary>Offers a code from another device: when it arrives, or later (catch-up) while it can still be used.</summary>
    void OfferCode(StoredClip sc, bool live)
    {
        if (Settings.Paused || sc.Clip.IsExpired(Clock.NowMs()) || sc.Clip.Src == DeviceId) return;
        if (!live && Clock.NowMs() - sc.Clip.Ts > 3 * 60_000) return;
        if (!_offeredCodes.Add(sc.Id)) return;
        OnCode?.Invoke(sc);
    }

    /// <summary>Something was copied on this PC.</summary>
    public void LocalCopy(CopiedContent content)
    {
        if (Settings.Paused)
        {
            if (content is CopiedContent.Image { Announced: { } a }) _node.CancelImage(a);
            return;
        }
        var id = Send(content);
        // A list for pasting in order puts its next item in place of the copy.
        if (!IsCollecting) SetClipboard(id);
    }

    /// <summary>Sends a copy to the other devices. Returns the history item that holds it, if one does.</summary>
    string? Send(CopiedContent content)
    {
        var app = Settings.SourceApps ? content.App : null;
        switch (content)
        {
            case CopiedContent.Text t:
                // A cleaned link goes without its formats, which still carry the original (PROTOCOL.md §13.7).
                if (Cleaned(t.Value) is { } clean) t = new CopiedContent.Text(clean, ContentKey.Text(clean));
                if (NewestIf(t.Key) is { } sameText)
                {
                    Log.Write("clipboard: already the newest clip, not sent again");
                    return sameText.Id;
                }
                if (System.Text.Encoding.UTF8.GetByteCount(t.Value) > Wire.MaxText)
                {
                    Show(Loc.S("TooLarge"), NoticeTone.Warning);
                    return _node.AddLocalOnly("text", t.Value, null, null, app: app)?.Id;
                }
                return Sent(_node.SendText(t.Value, html: t.Html, rtf: t.Rtf, detectSensitive: Settings.DetectSensitive, app: app));
            case CopiedContent.Files f:
                if (Settings.SendCopiedFiles) _ = SendFilesAsync(f.Paths, f.CopiedAt);
                return null;
            case CopiedContent.Image img:
                if (!Settings.SyncImages)
                {
                    CancelImage(img.Announced);
                    return null;
                }
                // The newest clip has lost its location already, so the copy is compared without one (PROTOCOL.md §13.5).
                if (Settings.RemovePhotoLocation) img = img with { Data = ImageLocation.Remove(img.Data) };
                if (NewestIf("f:" + Hex.Encode(System.Security.Cryptography.SHA256.HashData(img.Data))) is { } sameImage)
                {
                    CancelImage(img.Announced);
                    Log.Write("clipboard: already the newest clip, not sent again");
                    return sameImage.Id;
                }
                if (img.Data.Length > NearclipNode.AutomaticTransferLimit)
                {
                    CancelImage(img.Announced);
                    QueueLargeImage(img);
                    return null;
                }
                return Sent(_node.SendImage(img.Data, img.Mime, img.Width, img.Height, img.Announced, app: app));
            default:
                return null;
        }
    }

    string? Sent(StoredClip? sc)
    {
        if (sc is null) return null;
        OnActivity?.Invoke();
        _ = ReadTitleAsync(sc);
        return sc.Id;
    }

    /// <summary>An image was just copied here and is about to be encoded: lets the other devices show it arriving right
    /// away (PROTOCOL.md §6.6). Returns the id to pass along, or null.</summary>
    public string? AnnounceImage() =>
        Settings.Paused || !Settings.SyncImages || ConnectedCount == 0 ? null : _node.AnnounceImage();

    public void CancelImage(string? id)
    {
        if (id is not null) _node.CancelImage(id);
    }

    public void TogglePin(ClipItem item)
    {
        // Codes and sensitive text cannot be pinned (PROTOCOL.md §12.4).
        if (!item.Pinned && !item.CanPin) return;
        foreach (var id in item.Ids) _node.SetPinned(id, !item.Pinned);
    }

    public void Delete(ClipItem item) => Delete(new[] { item });

    public void ClearHistory()
    {
        CommitDeletion();
        _node.ClearHistory();
    }

    // ------------------------------------------------------------------ snippets, sensitive items, Copy text (§7.1)

    public bool SaveSnippet(string text, string folder) => _node.SaveSnippet(text, folder) is not null;

    /// <summary>Editing a snippet saves a new one and deletes the old one everywhere.</summary>
    public bool EditSnippet(ClipItem item, string text, string folder) => _node.EditSnippet(item.Clip.Id, text, folder) is not null;

    public bool IsRevealed(ClipItem item) => _revealed.Contains(item.Id);

    /// <summary>Sensitive text that shows only what it is.</summary>
    public bool IsMasked(ClipItem item) => item.IsSensitive && !IsRevealed(item);

    public void ToggleReveal(ClipItem item)
    {
        if (!_revealed.Remove(item.Id)) _revealed.Add(item.Id);
        Raise(ModelChange.History);
    }

    /// <summary>Recognizes the text in an image item and copies it on this PC only.</summary>
    public async Task CopyTextAsync(ClipItem item)
    {
        if (_node.ReadBlob(item.Clip.Id) is not { } blob) return;
        Show(Loc.S("Ocr_Reading"), NoticeTone.Info);
        IReadOnlyList<string> lines;
        try { lines = await TextRecognition.RecognizeAsync(blob); }
        catch (Exception e)
        {
            Log.Write("copy text failed: " + e.Message);
            lines = [];
        }
        if (lines.Count == 0)
        {
            Show(Loc.S("Ocr_None"), NoticeTone.Warning);
            return;
        }
        if (await CopyHereAsync(string.Join("\r\n", lines))) Show(Loc.F("Ocr_Copied", lines.Count), NoticeTone.Success);
    }

    // ------------------------------------------------------------------ drag and drop (§7.1)

    // What is dropped here is not on this PC's clipboard, so it does not change what "Undo" knows (§8.3).

    /// <summary>Text dropped on the history: sent like a new copy.</summary>
    public void SendDroppedText(string text, string? html)
    {
        if (Settings.Paused || text.Length == 0) return;
        if (System.Text.Encoding.UTF8.GetByteCount(text) > Wire.MaxText)
        {
            Show(Loc.S("TooLarge"), NoticeTone.Warning);
            return;
        }
        var clean = Cleaned(text);
        Sent(_node.SendText(clean ?? text, html: clean is null ? html : null, detectSensitive: Settings.DetectSensitive));
    }

    /// <summary>A picture dropped on the history: sent like a new copy.</summary>
    public void SendDroppedImage(byte[] png, int width, int height)
    {
        if (!Settings.Paused) Send(new CopiedContent.Image(png, "image/png", width, height));
    }

    /// <summary>Files dropped on the history go to the other computers as a copied batch.</summary>
    public void SendDroppedFiles(IReadOnlyList<string> paths)
    {
        if (!Settings.Paused && paths.Count > 0) _ = SendFilesAsync(paths, Clock.NowMs());
    }

    // ------------------------------------------------------------------ copied files (PROTOCOL.md §12.7)

    /// <summary>Offers copied files (folders zipped) to the other computers as one batch.</summary>
    async Task SendFilesAsync(IReadOnlyList<string> paths, long copiedAt)
    {
        if (Settings.Paused) return;
        var batch = await Task.Run(() =>
        {
            var temp = Path.Combine(Path.GetTempPath(), "Nearclip", "Outgoing", Guid.NewGuid().ToString("N"));
            try
            {
                return PrepareFiles(paths, temp) is { } files ? _node.OfferCopiedFiles(files, copiedAt) : null;
            }
            catch (Exception e)
            {
                Log.Write("copied files: " + e.Message);
                return null;
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch (Exception) { }
            }
        });
        if (batch is { Ids.Count: > 0 })
        {
            _filesAt = Math.Max(_filesAt, copiedAt);
            OnActivity?.Invoke();
        }
        else if (batch is null) Log.Write("copied files: not sent (more than 20 files or 200 MB, or unreadable)");
    }

    /// <summary>The files of a copy, a folder as &lt;name&gt;.zip; null when the batch would be over 20 files or 200 MB.</summary>
    static List<(string Path, string Name)>? PrepareFiles(IReadOnlyList<string> paths, string temp)
    {
        if (paths.Count > Wire.MaxBatchFiles) return null;
        var files = new List<(string, string)>();
        long total = 0;
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                total += new FileInfo(path).Length;
                if (total > Wire.MaxBatchBytes) return null;
                files.Add((path, Path.GetFileName(path)));
                continue;
            }
            if (!Directory.Exists(path)) continue;
            // Measured first: a folder over the limit is not zipped at all.
            long size = 0;
            var count = 0;
            foreach (var f in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 }))
            {
                size += new FileInfo(f).Length;
                if (++count > 100_000 || total + size > Wire.MaxBatchBytes) return null;
            }
            var zip = Zip(path, temp);
            total += new FileInfo(zip.Path).Length;
            if (total > Wire.MaxBatchBytes) return null;
            files.Add(zip);
        }
        return files.Count == 0 ? null : files;
    }

    /// <summary>A folder as &lt;name&gt;.zip.</summary>
    static (string Path, string Name) Zip(string folder, string temp)
    {
        Directory.CreateDirectory(temp);
        var name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        if (name.Length == 0) name = "Folder";
        var zip = WindowsFileName.FreePath(temp, name + ".zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(folder, zip, System.IO.Compression.CompressionLevel.Fastest, includeBaseDirectory: false);
        return (zip, name + ".zip");
    }

    public void AcceptBatch(string batch)
    {
        if (_node.AcceptBatch(batch).Any(x => !x.Accepted)) Show(Loc.S("Files_AcceptError"), NoticeTone.Warning);
    }

    public void DeclineBatch(string batch) => _node.DeclineBatch(batch);

    /// <summary>A folder for files that other apps open: a real one they can read (in the packaged app's TempState, which is
    /// not virtualized; in %TEMP%\Nearclip otherwise).</summary>
    internal static string SharedFolder(string name)
    {
        if (PackageInfo.IsPackaged)
        {
            try { return Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path, name); }
            catch (Exception e) { Log.Write("package temp folder unavailable: " + e.Message); }
        }
        return Path.Combine(Path.GetTempPath(), "Nearclip", name);
    }

    /// <summary>Received batches, exported for the clipboard.</summary>
    static string ClipboardFolder() => SharedFolder("Clipboard");

    /// <summary>Exports older than a day go; the clipboard may still hold the newest.</summary>
    static void CleanClipboardFolder() => CleanClipboardFolder(TimeSpan.FromDays(1), null);

    static void CleanClipboardFolder(TimeSpan age, string? keep)
    {
        try
        {
            var root = new DirectoryInfo(ClipboardFolder());
            if (!root.Exists) return;
            foreach (var dir in root.EnumerateDirectories())
                if (dir.Name != keep && DateTime.UtcNow - dir.CreationTimeUtc > age)
                    try { dir.Delete(true); } catch (Exception) { }
        }
        catch (Exception e) { Log.Write("clipboard folder cleanup: " + e.Message); }
    }

    /// <summary>A batch copied on another computer is in: export it and put the files on the clipboard.</summary>
    async Task ApplyBatchAsync(NodeEvent.BatchCompleted b)
    {
        var paths = await Task.Run(() =>
        {
            var dir = Path.Combine(ClipboardFolder(), b.Batch);
            try
            {
                CleanClipboardFolder(TimeSpan.FromMinutes(10), b.Batch);
                Directory.CreateDirectory(dir);
                var paths = new List<string>();
                foreach (var file in b.Files)
                {
                    var path = WindowsFileName.FreePath(dir, file.Name);
                    // One file that cannot be written does not cost the rest of the batch.
                    try
                    {
                        using (var output = File.Create(path)) _node.ExportReceivedFile(file.Id, output);
                        paths.Add(path);
                    }
                    catch (Exception e) { Log.Write("copied files: could not export one file: " + e.Message); }
                }
                return paths.Count > 0 ? paths : null;
            }
            catch (Exception e)
            {
                Log.Write("copied files: export failed: " + e.Message);
                return null;
            }
        });
        if (paths is null || Settings.Paused) return;
        if (WriteFiles?.Invoke(b.Batch, paths) == true) _filesAt = Math.Max(_filesAt, Clock.NowMs());
    }

    // ------------------------------------------------------------------ drag-out copies (DESIGN.md §7.1)

    /// <summary>Where an item dragged out of Nearclip is decrypted for the app it is dropped on, one folder per item.</summary>
    static string DragRoot() => Path.Combine(Path.GetTempPath(), "Nearclip", "Drag");

    /// <summary>The folder for a drag-out copy of <paramref name="id"/>. The others go once they have not been used for 10
    /// minutes: the app an item was dropped on has its own copy by then.</summary>
    internal static string DragFolder(string id)
    {
        var dir = Directory.CreateDirectory(Path.Combine(DragRoot(), id));
        // A copy dragged out again counts from now.
        try { dir.LastWriteTimeUtc = DateTime.UtcNow; } catch (Exception) { }
        _ = Task.Run(() => CleanDragFolder(TimeSpan.FromMinutes(10), id));
        return dir.FullName;
    }

    static void CleanDragFolder(TimeSpan age, string keep)
    {
        try
        {
            var root = new DirectoryInfo(DragRoot());
            if (!root.Exists) return;
            foreach (var dir in root.EnumerateDirectories())
                if (dir.Name != keep && DateTime.UtcNow - dir.LastWriteTimeUtc > age)
                    try { dir.Delete(true); } catch (Exception) { }
        }
        catch (Exception e) { Log.Write("drag folder cleanup: " + e.Message); }
    }

    static void DeleteFolder(string root)
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, true); }
        catch (Exception e) { Log.Write("temp folder cleanup: " + e.Message); }
    }

    // ------------------------------------------------------------------ app lock (DESIGN.md §7.3)

    bool _unlocked;
    DateTime _hiddenAt = DateTime.MinValue;
    /// <summary>The windows that show the history, or an item of it, and that the user is looking at.</summary>
    readonly HashSet<object> _surfaces = [];

    /// <summary>The history is showing.</summary>
    public bool HistoryVisible => _surfaces.Count > 0;
#if DEBUG
    /// <summary>Test VM hook (--debug-lock): the locked surfaces without Windows Hello.</summary>
    public bool DebugLocked { get; set; }
#endif

    /// <summary>App lock is on and the history needs Windows Hello before it shows. Toasts hide contents meanwhile.</summary>
    public bool IsLocked
    {
        get
        {
#if DEBUG
            if (DebugLocked) return true;
#endif
            if (!Settings.AppLock) return false;
            if (!_unlocked) return true;
            if (HistoryVisible) return false;
            return DateTime.UtcNow - _hiddenAt >= TimeSpan.FromMinutes(Math.Max(0, Settings.LockAfterMinutes));
        }
    }

    public void HistoryShown(object surface)
    {
        if (IsLocked) _unlocked = false;
        _surfaces.Add(surface);
    }

    public void HistoryHidden(object surface)
    {
        if (!_surfaces.Remove(surface) || HistoryVisible) return;
        _hiddenAt = DateTime.UtcNow;
        if (_revealed.Count > 0) _revealed.Clear();
        // With "Lock after: Immediately" it is locked now.
        if (Settings.AppLock) Raise(ModelChange.Settings);
    }

    /// <summary>Unlocks with Windows Hello, the prompt owned by <paramref name="hwnd"/>.</summary>
    public async Task<bool> UnlockAsync(IntPtr hwnd)
    {
        if (!await AppLock.VerifyAsync(hwnd, Loc.Plain(Loc.S("Locked_Title")))) return false;
        _unlocked = true;
        Raise(ModelChange.Settings);
        return true;
    }

    /// <summary>Turns App lock on (after Windows Hello confirms it works) or off. Turning it off asks for Windows Hello too,
    /// since Settings opens from the tray while history is locked; once Windows Hello is gone it simply turns off.</summary>
    public async Task<bool> SetAppLockAsync(bool on, IntPtr hwnd)
    {
        if (on && !await AppLock.VerifyAsync(hwnd, Loc.Plain(Loc.S("Lock_Title")))) return false;
        if (!on && Settings.AppLock && await AppLock.IsAvailableAsync()
            && !await AppLock.VerifyAsync(hwnd, Loc.Plain(Loc.S("Locked_Title")))) return false;
        Settings.AppLock = on;
        _unlocked = true;
        SaveSettings();
        return true;
    }

    // ------------------------------------------------------------------ storage (§12.9)

    public StorageUsage Usage() => _node.Usage();

    public void DeleteReceivedFiles()
    {
        _node.DeleteAllReceivedFiles();
        FileTransfers = _node.FileTransfers();
        Raise(ModelChange.Transfers);
    }

    // ------------------------------------------------------------------ devices & settings

    public void Rename(string name)
    {
        var t = name.Trim();
        if (t.Length == 0 || t == DeviceName) return;
        DeviceName = t;
        _node.Rename(t);
        Raise(ModelChange.Identity);
    }

    public void Remove(MemberRecord member) => _node.RemoveMember(member.Id);

    public void LeaveGroup() => _node.LeaveGroup();

    // ------------------------------------------------------------------ pausing (DESIGN.md §8.4)

    readonly DispatcherQueueTimer _pauseTimer;
    static readonly TimeSpan LongestPause = TimeSpan.FromHours(1);

    /// <summary>What "Pause syncing" offers: the text and for how long (null: until the user resumes).</summary>
    public static (string Text, TimeSpan? Time)[] PauseChoices =>
        [(Loc.S("Pause15"), TimeSpan.FromMinutes(15)), (Loc.S("Pause60"), LongestPause), (Loc.S("PauseIndefinitely"), null)];

    /// <summary>Pauses until the user resumes, or resumes.</summary>
    public void SetPaused(bool paused) => SetPaused(paused, 0);

    /// <summary>Pauses for a while; without a time until the user resumes.</summary>
    public void PauseFor(TimeSpan? time) => SetPaused(true, time is { } t ? Clock.NowMs() + (long)t.TotalMilliseconds : 0);

    void SetPaused(bool paused, long until)
    {
        Settings.Paused = paused;
        Settings.PausedUntil = until;
        Settings.Save();
        _node.SetPaused(paused);
        if (paused)
        {
            Online = [];
            Batteries = [];
        }
        CheckPause();
        Raise(ModelChange.Settings | ModelChange.Online);
    }

    /// <summary>The pause ends by itself.</summary>
    public bool IsPausedForAWhile => Settings is { Paused: true, PausedUntil: > 0 };

    /// <summary>"Paused · resumes at 5:30 PM", or "Syncing paused".</summary>
    public string PausedText => IsPausedForAWhile
        ? Loc.F("PausedUntil", TextTools.ShortTime(DateTimeOffset.FromUnixTimeMilliseconds(Settings.PausedUntil).LocalDateTime, Format.Regional))
        : Loc.S("Status_Paused");

    /// <summary>Resumes when a timed pause is over. A sleeping PC misses the end, so this also runs when Nearclip starts and when
    /// the PC wakes.</summary>
    public void CheckPause()
    {
        _pauseTimer.Stop();
        if (!IsPausedForAWhile) return;
        var left = Settings.PausedUntil - Clock.NowMs();
        // More time than anyone can choose is left when the clock was set back.
        if (left <= 0 || left > LongestPause.TotalMilliseconds)
        {
            SetPaused(false);
            return;
        }
        _pauseTimer.Interval = TimeSpan.FromMilliseconds(left);
        _pauseTimer.Start();
    }

    // ------------------------------------------------------------------ settings

    /// <summary>Days to keep text with links, and images (DESIGN.md §9.10); 0: forever.</summary>
    public int RetentionText => Settings.RetentionText ?? Settings.RetentionDays;
    public int RetentionImages => Settings.RetentionImages ?? Settings.RetentionDays;

    public void SetRetention(int textDays, int imageDays)
    {
        (Settings.RetentionText, Settings.RetentionImages) = (textDays, imageDays);
        _node.SetRetention(textDays, imageDays);
        SaveSettings();
    }

    public void SetSyncImages(bool on)
    {
        Settings.SyncImages = on;
        Settings.Save();
        _node.SetSyncImages(on);
        Raise(ModelChange.Settings);
    }

    public void SetReceiveCopiedFiles(bool on)
    {
        Settings.ReceiveCopiedFiles = on;
        Settings.Save();
        _node.SetAutoReceiveCopiedFiles(on);
        Raise(ModelChange.Settings);
    }

    public void SetOpenLinks(bool on)
    {
        Settings.OpenLinks = on;
        _node.SetOpensLinks(on);
        SaveSettings();
    }

    public void SetRemovePhotoLocation(bool on)
    {
        Settings.RemovePhotoLocation = on;
        _node.SetRemovesPhotoLocation(on);
        SaveSettings();
    }

    /// <summary>Off also deletes what was recognized on this PC (DESIGN.md §8.6).</summary>
    public void SetSearchImages(bool on)
    {
        Settings.SearchImages = on;
        _node.SetReadsImageText(on);
        SaveSettings();
    }

    public void SaveSettings()
    {
        Settings.Save();
        Raise(ModelChange.Settings);
    }

    // ------------------------------------------------------------------ pairing

    /// <summary>Call while an Add-device surface is visible: keeps a fresh QR ticket and advertises pairing mode.</summary>
    public void BeginAddDevice()
    {
        _ticketDemand++;
        _node.SetPairingMode(true);
        if (Ticket is null || Ticket.ExpiresAt < DateTimeOffset.UtcNow.AddSeconds(30)) RequestTicket();
    }

    public void EndAddDevice()
    {
        _ticketDemand = Math.Max(0, _ticketDemand - 1);
        if (_ticketDemand > 0) return;
        _node.SetPairingMode(false);
        _node.CancelTicket();
        Ticket = null;
        Raise(ModelChange.Ticket);
    }

    void RequestTicket()
    {
        if (Port <= 0) return;
        Ticket = _node.CreateTicket();
        Raise(ModelChange.Ticket);
    }

    public bool JoinLink(string link, bool includeHistory)
    {
        if (PairingInvite.TryParse(link) is not { } invite) return false;
        SetJoin(new JoinState(JoinPhase.Connecting, invite.Name.Length > 0 ? invite.Name : Loc.S("AnotherDevice")));
        _node.Join(invite, includeHistory);
        return true;
    }

    public void PairWith(NearbyDevice device, bool includeHistory)
    {
        SetJoin(new JoinState(JoinPhase.Connecting, device.Name));
        _node.PairWithCode(device.Id, includeHistory);
    }

    public void PairWithAddress(string host, int port, bool includeHistory)
    {
        SetJoin(new JoinState(JoinPhase.Connecting, host));
        _node.PairWithCode(host, port, includeHistory);
    }

    public void ConfirmOffer(string code) => _node.ConfirmOffer(code);

    public void CancelJoin()
    {
        _node.CancelJoin();
        SetJoin(JoinState.Idle);
    }

    public void DismissJoin() => SetJoin(JoinState.Idle);

    public void FailJoin(string reason) => SetJoin(new JoinState(JoinPhase.Failed, Reason: reason));

    void SetJoin(JoinState s)
    {
        Join = s;
        Raise(ModelChange.Join);
    }

    public void AnswerPrompt(bool accept)
    {
        if (PairPrompt is { } p) _node.AnswerPairPrompt(accept, p.PeerId);
        if (!accept)
        {
            PairPrompt = null;
            Raise(ModelChange.Prompt);
        }
    }

    public static string FailureText(string reason) => reason switch
    {
        "invite_here" => Loc.S("Fail_InviteHere"),
        "group_conflict" => Loc.S("Fail_GroupConflict"),
        "group_changed" => Loc.S("Fail_GroupChanged"),
        "declined" => Loc.S("Fail_Declined"),
        "no_ticket" => Loc.S("Fail_Expired"),
        "unreachable" or "io" => Loc.S("Fail_Unreachable"),
        "timeout" => Loc.S("Fail_Timeout"),
        "busy" => Loc.S("Fail_Busy"),
        "self" => Loc.S("Fail_Self"),
        "bad_uri" => Loc.S("Fail_BadLink"),
        _ => Loc.S("Fail_Generic"),
    };

    public void Show(string text, NoticeTone tone)
    {
        Notice = new Notice(text, tone);
        _noticeTimer.Stop();
        _noticeTimer.Start();
        Raise(ModelChange.Notice);
    }

    // ------------------------------------------------------------------ engine events

    void Insert(StoredClip sc)
    {
        if (History.Any(c => c.Id == sc.Id)) return;
        var i = History.FindIndex(c => c.OrderingTs <= sc.OrderingTs);
        History.Insert(i < 0 ? History.Count : i, sc);
        RebuildItems();
        if (sc.Clip.IsImage)
        {
            ImageReader.Wake();
            QrCodes.Wake();
        }
    }

    async void QueueLargeImage(CopiedContent.Image image)
    {
        var targets = OtherMembers.Where(m => _node.PolicyFor(m.Id) is { Send: true, Images: true }).Select(m => m.Id).ToArray();
        var name = image.Mime == "image/jpeg" ? "Nearclip.jpg" : "Nearclip.png";
        var count = await Task.Run(() =>
        {
            return targets.Count(peer =>
            {
                try
                {
                    _node.QueueImage(image.Data, name, peer);
                    return true;
                }
                catch (Exception e) { Log.Write("Image request: " + e.Message); return false; }
            });
        });
        Show(Loc.S(count == 0 ? "Files_Error" : "Files_Queued"), count == 0 ? NoticeTone.Warning : NoticeTone.Info);
    }

    async void Handle(NodeEvent e)
    {
        try { await HandleAsync(e); }
        catch (Exception ex) { Log.Write("event handling failed: " + ex); }
    }

    async Task HandleAsync(NodeEvent e)
    {
        switch (e)
        {
            case NodeEvent.FileTransfersChanged:
                FileTransfers = _node.FileTransfers();
                Raise(ModelChange.Transfers);
                break;
            case NodeEvent.FileReceived f:
                await SaveToFolderAsync(f.File);
                break;
            case NodeEvent.Ready r:
                Port = r.Port;
                Addresses = _node.Snapshot().Addresses.ToList();
                if (_ticketDemand > 0) RequestTicket();
                Raise(ModelChange.Network);
                break;
            case NodeEvent.TicketCreated t:
                Ticket = t.Ticket;
                Raise(ModelChange.Ticket);
                break;
            case NodeEvent.TicketExpired:
                Ticket = null;
                if (_ticketDemand > 0) RequestTicket();
                Raise(ModelChange.Ticket);
                break;
            case NodeEvent.PairCode c:
                if (!Join.IsBusy) break; // the user already cancelled this attempt
                SetJoin(new JoinState(c.ConfirmOffer ? JoinPhase.ConfirmOffer : JoinPhase.Confirm, c.PeerName.Length > 0 ? c.PeerName : Join.Name, c.Code, Merge: c.Merge));
                break;
            case NodeEvent.PairPromptShown p:
                PairPrompt = p.Prompt;
                Raise(ModelChange.Prompt);
                OnPairPrompt?.Invoke(p.Prompt);
                break;
            case NodeEvent.PairPromptDismissed:
                PairPrompt = null;
                Raise(ModelChange.Prompt);
                break;
            case NodeEvent.Paired p:
                if (p.Joined)
                {
                    SetJoin(new JoinState(JoinPhase.Success, p.PeerName));
                }
                else
                {
                    PairPrompt = null;
                    JustJoined = p.PeerName;
                    Show(Loc.F("Pair_Joined", p.PeerName), NoticeTone.Success);
                    Raise(ModelChange.Prompt);
                }
                OnPaired?.Invoke(p.PeerName, p.Joined);
                Refresh();
                break;
            case NodeEvent.PairFailed f:
                // A failure that arrives after the user cancelled (e.g. the other side declines a moment later) must
                // not resurface as a stale "Couldn't connect" the next time Add device opens.
                if (!Join.IsBusy) break;
                SetJoin(new JoinState(JoinPhase.Failed, f.PeerName ?? Join.Name, Reason: f.Reason));
                break;
            case NodeEvent.PeerUp u:
                Online.Add(u.Member.Id);
                Routes[u.Member.Id] = u.Route;
                var idx = Members.FindIndex(m => m.Id == u.Member.Id);
                if (idx >= 0) Members[idx] = u.Member; else Members.Add(u.Member);
                Raise(ModelChange.Online | ModelChange.Members);
                break;
            case NodeEvent.PeerDown d:
                Online.Remove(d.Id);
                Routes.Remove(d.Id);
                Batteries.Remove(d.Id);
                LastSeen[d.Id] = Clock.NowMs();
                Raise(ModelChange.Online);
                break;
            case NodeEvent.PeerStatus s:
                if (s.Battery is { } battery) Batteries[s.Id] = battery; else Batteries.Remove(s.Id);
                Raise(ModelChange.Battery);
                break;
            case NodeEvent.OpenRequest r:
                await OpenRequestedAsync(r);
                break;
            case NodeEvent.ClipAdded a:
                Insert(a.Clip);
                Raise(ModelChange.History);
                if (a.Local) break;
                if (a.Clip.Clip.IsCode)
                {
                    OnActivity?.Invoke();
                    OfferCode(a.Clip, a.Live);
                    break;
                }
                var wasShown = _transfers.ContainsKey(a.Clip.Id) && EndTransfer(a.Clip.Id);
                OnActivity?.Invoke();
                var clip = a.Clip.Clip;
                var copied = false;
                // While a list for pasting in order is open the clipboard is the list's (DESIGN.md §9.1).
                if (a.Apply && Settings.AutoApply && !Settings.Paused && !IsCollecting && !(clip.IsImage && !Settings.SyncImages))
                {
                    var blob = clip.IsImage ? _node.ReadBlob(clip.Id) : null;
                    if (!clip.IsImage || blob is not null)
                    {
                        // Already on the clipboard (copied here too, or put there by another sync app): not written
                        // again and no toast, unless its progress was showing.
                        var written = await ApplyAsync(a.Clip, blob);
                        if (written || wasShown) OnReceive?.Invoke(a.Clip);
                        copied = true;
                    }
                }
                if (wasShown && !copied) OnReceivedQuietly?.Invoke(a.Clip);
                UpdateShownTransfer();
                break;
            case NodeEvent.TransferChanged tc:
                HandleTransfer(tc.Transfer);
                break;
            case NodeEvent.ClipsDeleted d:
                var set = d.Ids.ToHashSet();
                History.RemoveAll(x => set.Contains(x.Id));
                _deleting.ExceptWith(set);
                RebuildItems();
                if (Replaced is { } replaced && set.Contains(replaced.Earlier)) SetClipboard(_onClipboard);
                QrCodes.Wake();
                Raise(ModelChange.History);
                break;
            case NodeEvent.FoldersChanged f:
                _leavingFolder.ExceptWith(f.Clips.Select(c => c.Id));
                Update(f.Clips);
                break;
            case NodeEvent.TitlesStored t:
                Update(t.Clips);
                break;
            case NodeEvent.ClipUpdated u:
                var i = History.FindIndex(x => x.Id == u.Clip.Id);
                if (i >= 0 && History[i] with { ImageText = u.Clip.ImageText } == u.Clip)
                {
                    // Many of these come while images are being read: the rows stay as they are.
                    History[i] = u.Clip;
                    if (Items.Find(x => x.Id == u.Clip.Id) is { } read) read.Clip = u.Clip;
                    Raise(ModelChange.ImageText);
                    break;
                }
                if (i >= 0) History[i] = u.Clip;
                RebuildItems();
                Raise(ModelChange.History);
                break;
            case NodeEvent.MembersChanged m:
                Members = m.Members.ToList();
                if (m.Repair is { } repair) Repair = repair.ToDictionary();
                Raise(ModelChange.Members);
                break;
            case NodeEvent.RulesChanged r:
                Rules = r.Rules.ToDictionary(x => x.Device, x => x.Rule);
                Raise(ModelChange.Members);
                break;
            case NodeEvent.Restored:
                Refresh();
                ImageReader.Wake();
                QrCodes.Wake();
                break;
            case NodeEvent.BatchCompleted b:
                FileTransfers = _node.FileTransfers();
                Raise(ModelChange.Transfers);
                OnActivity?.Invoke();
                // A computer pastes it like a clip: when it is the newest copy and auto-copy is on (PROTOCOL.md §12.7).
                if (b.Apply && Settings.AutoApply && !Settings.Paused && !IsCollecting) await ApplyBatchAsync(b);
                break;
            case NodeEvent.NearbyChanged n:
                Nearby = n.Nearby.ToList();
                Raise(ModelChange.Nearby);
                break;
            case NodeEvent.Left l:
                Refresh();
                Online = [];
                Routes = [];
                Batteries = [];
                if (l.Reason == "removed") Show(Loc.S("Removed_Notice"), NoticeTone.Warning);
                Raise(ModelChange.All);
                break;
            case NodeEvent.TooLarge:
                Show(Loc.S("TooLarge"), NoticeTone.Warning);
                break;
            case NodeEvent.PausedChanged:
                Raise(ModelChange.Settings);
                break;
            case NodeEvent.TailnetChanged tc:
                Tailnet = tc.Status;
                if (tc.Status.IsRunning || tc.Status.State == "off") TailnetSigningIn = false;
                Raise(ModelChange.Remote);
                break;
            case NodeEvent.Log l:
                Log.Write("engine: " + l.Message);
                break;
        }
    }

    // ------------------------------------------------------------------ images on their way (PROTOCOL.md §6.6)

    void HandleTransfer(IncomingTransfer t)
    {
        if (!Settings.SyncImages) return;
        if (t.State == TransferState.Failed)
        {
            var wasShown = EndTransfer(t.Id);
            if (wasShown && t.Reason != "cancelled") OnTransferFailed?.Invoke(t);
            UpdateShownTransfer();
            return;
        }
        var isNew = !_transfers.ContainsKey(t.Id);
        _transfers[t.Id] = t;
        if (!isNew)
        {
            UpdateShownTransfer();
            return;
        }
        _transferOrder.Add(t.Id);
        var timer = _ui.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (!_transfers.ContainsKey(t.Id)) return;
            _visibleTransfers.Add(t.Id);
            UpdateShownTransfer();
        };
        timer.Start();
    }

    /// <summary>Forgets a transfer; returns whether it was the one shown.</summary>
    bool EndTransfer(string id)
    {
        var wasShown = ShownTransfer?.Id == id;
        _transfers.Remove(id);
        _transferOrder.Remove(id);
        _visibleTransfers.Remove(id);
        return wasShown;
    }

    void UpdateShownTransfer()
    {
        // Nothing that arrives is copied while a list for pasting in order is open, so no toast announces it (DESIGN.md §9.1).
        var id = IsCollecting ? null : _transferOrder.LastOrDefault(x => _visibleTransfers.Contains(x));
        var next = id is not null && _transfers.TryGetValue(id, out var t) ? t : null;
        if (next == ShownTransfer) return;
        ShownTransfer = next;
        OnShownTransfer?.Invoke(next);
    }
}
