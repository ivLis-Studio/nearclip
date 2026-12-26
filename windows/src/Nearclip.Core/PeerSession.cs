using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>What stands next to a clip: its pin state (PROTOCOL.md §12.4), its folder (§14.3) and its keywords (§15.2), each with the time it
/// changed last.</summary>
internal sealed record ClipState((bool Pinned, long Ts)? Pin, (string Name, long Ts)? Folder, (string[] Words, long Ts)? Keywords = null)
{
    /// <summary>As much of it as this peer knows of.</summary>
    public ClipState For(PeerSession s) => new(s.SupportsPins ? Pin : null, s.SupportsFolders ? Folder : null, s.SupportsKeywords ? Keywords : null);
}

internal sealed class PendingBlob(Clip clip, bool live, long order, ClipState state)
{
    public Clip Clip { get; } = clip;
    public bool Live { get; } = live;
    public long Order { get; } = order;
    public ClipState State { get; } = state;
    /// <summary>The picture as far as it is here. The memory for all of it comes with the first piece: anything can be announced.</summary>
    public byte[] Data { get; private set; } = [];
    public int Received { get; private set; }
    public uint Next { get; private set; }
    /// <summary>When the last piece came.</summary>
    public DateTime Updated { get; private set; }

    public void Append(ReadOnlySpan<byte> piece)
    {
        if (Next == 0) Data = new byte[Clip.Size ?? 0];
        piece.CopyTo(Data.AsSpan(Received));
        Received += piece.Length;
        Next++;
        Updated = DateTime.UtcNow;
    }
}

/// <summary>The clips a peer still gets, in order and each one once, and what has to follow them.</summary>
internal sealed class ClipBacklog
{
    /// <summary>Answers that wait in it. A peer asks for the next one when it has the last.</summary>
    const int MostAnswers = 100;

    readonly Queue<(string? Id, Action? Answer)> _next = new();
    readonly HashSet<string> _waiting = [];
    int _answers;

    public void Add(string id)
    {
        if (_waiting.Add(id)) _next.Enqueue((id, null));
    }

    /// <summary>Sends something when everything before it is out.</summary>
    public void Then(Action answer)
    {
        if (_answers >= MostAnswers) return;
        _answers++;
        _next.Enqueue((null, answer));
    }

    /// <summary>The next clip, after the answers that stand before it. Null: nothing is left.</summary>
    public string? Next()
    {
        while (_next.TryDequeue(out var next))
        {
            if (next.Id is { } id)
            {
                _waiting.Remove(id);
                return id;
            }
            _answers--;
            next.Answer!();
        }
        return null;
    }
}

internal sealed record PairAcceptInfo(string GroupId, byte[] Key, MemberRecord Device, List<MemberRecord> Members);

internal sealed record PairOutcome(PairAcceptInfo? Accept, NearclipException? Error);

/// <summary>What a member session proves and is keyed with: the current key of the group, or one that this device used before (PROTOCOL.md §4.1, §5.3, §16.2).</summary>
internal sealed record GroupKeys(string Tag, byte[] Auth)
{
    public GroupKeys(byte[] groupKey) : this(NcCrypto.GroupTag(groupKey), NcCrypto.AuthKey(groupKey)) { }
}

/// <summary>How to start pairing with a device (PROTOCOL.md §5.3).</summary>
internal enum PairingStart
{
    /// <summary>Join its group.</summary>
    Join,
    /// <summary>Ask to join, and say which devices would be lost by that, so it can turn the request into an offer.</summary>
    Ask,
    /// <summary>Offer it a place in this group.</summary>
    Offer,
}

/// <summary>One TCP connection: handshake (member / pair-qr / pair-code) and the encrypted message stream.
/// All state lives on the node queue; only socket reads/writes run elsewhere.</summary>
internal sealed class PeerSession
{
    public enum SessionRole { Client, Server }
    public enum SessionMode { None, Member, PairQr, PairCode }
    public enum SessionPhase { Connecting, AwaitHello, AwaitNonce, AwaitPairRequest, AwaitDecision, AwaitOfferReply, ConfirmOffer, AwaitPairResult, Established, Closed }

    sealed record OutFrame(byte[] Bytes, bool CloseAfter);

    readonly NearclipNode _node;
    readonly IReadOnlyList<DialCandidate> _targets;
    readonly KeyPair _eph = new();
    readonly byte[] _myNonce = NcCrypto.Random(16);
    readonly Channel<OutFrame> _outbox = Channel.CreateUnbounded<OutFrame>(new UnboundedChannelOptions { SingleReader = true });
    readonly CancellationTokenSource _cts = new();
    readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    byte[] _myHello = [];
    byte[] _peerHello = [];
    byte[] _peerEph = [];
    byte[]? _commitment;
    /// <summary><c>TH</c> of a member session (PROTOCOL.md §4.1).</summary>
    byte[] _transcript = [];
    byte[]? _peerProof;
    FrameCipher? _send;
    FrameCipher? _recv;
    Socket? _socket;
    Task _readTask = Task.CompletedTask;
    bool _closed;
    bool _closing;
    long _queued;
    int _socketDisposed;

    public SessionRole Role { get; }
    public SessionMode Mode { get; private set; }
    public SessionPhase Phase { get; private set; }
    /// <summary>When the connection was there. Dialing has a limit of its own (<see cref="Dialer.RaceAsync"/>): over Bluetooth it takes a while.</summary>
    public DateTime Opened { get; private set; } = DateTime.UtcNow;
    public bool Retired { get; set; }
    /// <summary>The members as the welcome of this side had them (PROTOCOL.md §4.4).</summary>
    public List<MemberRecord> Told { get; set; } = [];
    public bool SupportsPolicies { get; set; }
    public bool SupportsFreshHistory { get; private set; }
    public bool SupportsClipReceipts { get; private set; }
    public bool SupportsFiles { get; set; }
    public bool SupportsFileWindow { get; set; }
    public bool SupportsMerge { get; private set; }
    /// <summary>This side's active members without the peer, and the ones the peer sent (PROTOCOL.md §5.3).</summary>
    public List<MemberRecord> LocalGroup { get; private set; } = [];
    public List<MemberRecord> OtherGroup { get; private set; } = [];
    /// <summary>The accepting side has other devices too: both groups become the initiator's.</summary>
    public bool Merging { get; private set; }
    /// <summary>The offer comes from this device's own group, whose current key it does not have.</summary>
    public bool Rejoining { get; private set; }
    /// <summary>Set when the session uses a key that this device does not use any more (PROTOCOL.md §5.3, §16.2). It then only hands over the current one.</summary>
    public GroupKeys? Handover { get; private set; }
    /// <summary>The tag of the key that the session uses.</summary>
    public string Tag => Handover?.Tag ?? _node.GroupTag;
    /// <summary>The tag of the peer's current key, when the session uses an older one of it, and whether that is of another group (PROTOCOL.md §16.2).</summary>
    public string? PeerTag { get; private set; }
    public bool HasMoved { get; private set; }
    /// <summary>The peer gives its key to this device. Until it is there, the session is no connection.</summary>
    public bool AwaitsKey { get; set; }
    bool _askedWithGroup;
    public bool SupportsRekey { get; set; }
    /// <summary>PROTOCOL.md §12.1: clear markers, refused receipts, synced pins, copied files.</summary>
    public bool SupportsClear { get; private set; }
    public bool SupportsReceipt2 { get; private set; }
    public bool SupportsPins { get; private set; }
    public bool SupportsFileClips { get; private set; }
    /// <summary>PROTOCOL.md §13.1: opening links, battery levels, text in images.</summary>
    public bool SupportsOpen { get; private set; }
    public bool SupportsStatus { get; private set; }
    public bool SupportsImageText { get; private set; }
    /// <summary>PROTOCOL.md §14.1: folders, titles of links, what a device gets.</summary>
    public bool SupportsFolders { get; private set; }
    public bool SupportsTitles { get; private set; }
    public bool SupportsRules { get; private set; }
    /// <summary>PROTOCOL.md §15.1: keywords, pictures of links.</summary>
    public bool SupportsKeywords { get; private set; }
    public bool SupportsLinkPictures { get; private set; }
    /// <summary>PROTOCOL.md §16.1: the whole history, folders that fill themselves.</summary>
    public bool SupportsDays { get; private set; }
    public bool SupportsFolderRules { get; private set; }
    /// <summary>Ages count up to this (PROTOCOL.md §12.1, §16.3).</summary>
    public long MaxAgeMs => SupportsDays ? Wire.MaxHistoryAgeMs : Wire.MaxAgeMs;
    /// <summary>The battery level the peer was told last, and when (§13.3).</summary>
    public (BatteryStatus Battery, long At)? SentBattery { get; set; }
    public string? PeerId { get; private set; }
    public string? PeerName { get; private set; }
    public string? PeerPlatform { get; private set; }
    public MemberRecord? PeerRecord { get; private set; }
    public string? ExpectedPeerId { get; init; }
    public Endpoint? DialedEndpoint { get; private set; }
    /// <summary>Accepted from a bridge on this device, the tailnet's or the one for Bluetooth (its remote address is meaningless).</summary>
    public bool IsRelayed { get; }
    /// <summary>What the session runs over (PROTOCOL.md §10.3, §16.10).</summary>
    public PeerRoute Route { get; private set; }
    public bool ReceivedWelcome { get; private set; }
    public bool GotPeerHello { get; private set; }
    public byte[]? PairSecret { get; set; }
    public string? HistoryToken { get; set; }
    public string? OfferedGroup { get; private set; }
    public bool ReceivedOffer { get; private set; }

    public void AcceptOffer()
    {
        if (Merging) LocalGroup = LocalGroup.Select(m => m with { HistoryToken = Ids.New() }).ToList();
        HistoryToken = Merging ? LocalGroup.Single(m => m.Id == _node.DeviceId).HistoryToken : Ids.New();
        Phase = SessionPhase.AwaitPairResult;
        SendJson(PairRequest(_node.OwnRecord with { HistoryToken = HistoryToken, Removed = false },
            roster: Merging ? LocalGroup : null));
    }
    public string? Sas { get; private set; }
    public string? RemoteHost { get; private set; }
    /// <summary>When it was dialed, the port of this side. The bridge for Bluetooth knows the connection by it (§16.10).</summary>
    public int LocalPort { get; private set; }
    public Action<PairOutcome>? OnPairResult { get; set; }
    public Dictionary<string, PendingBlob> PendingBlobs { get; } = new();
    public HashSet<string> SkipBlobs { get; } = new();
    /// <summary>Clips that were requested and have not come, each with the mark of its request. They and the pictures in <see cref="PendingBlobs"/> are not requested again
    /// (PROTOCOL.md §16.3).</summary>
    public Dictionary<string, long> Requested { get; } = new();
    /// <summary>What goes on when the peer says that everything up to a mark is out.</summary>
    public Dictionary<long, Action> AfterMark { get; } = new();
    public long LastMark { get; set; }
    /// <summary>The history of the peer comes in.</summary>
    public HistoryCatchUp? CatchUp { get; set; }
    /// <summary>It is compared when no other one comes in any more.</summary>
    public HistoryCatchUp? NextCatchUp { get; set; }
    /// <summary>History clips this peer still gets, and the bytes that wait to be written (see <see cref="NearclipNode.SendBacklog"/>).</summary>
    public ClipBacklog Backlog { get; } = new();
    /// <summary>Links it has without their picture. The pictures come after everything else (PROTOCOL.md §15.3).</summary>
    public ClipBacklog Pictures { get; } = new();
    public long Queued => Interlocked.Read(ref _queued);
    /// <summary>Over Bluetooth the next clip of the history follows when the peer has said that the last one is there: a new copy would wait for minutes behind all of them.</summary>
    public bool AwaitsPong { get; private set; }
    public DateTime LastSent { get; private set; } = DateTime.UtcNow;
    public DateTime LastReceived { get; private set; } = DateTime.UtcNow;
    /// <summary>So long after that the peer counts as gone. Over Bluetooth a long text is one frame, which can take a slow phone a minute, and the system says itself when a connection is lost (§16.10).</summary>
    TimeSpan Silence => TimeSpan.FromSeconds(Route == PeerRoute.Nearby ? 120 : 45);
    public NearclipException? CloseError { get; private set; }
    public Task Drained => _drained.Task;

    public bool IsClosed => _closed;
    public bool IsClosing => _closing || _closed;
    /// <summary>Set when this device switched groups: anything still arriving on the session belongs to the old group.</summary>
    public bool Detached { get; set; }
    public bool IsMember => Mode == SessionMode.Member && Phase == SessionPhase.Established && !_closed && !_closing;
    public bool IsPairing => Mode is SessionMode.PairQr or SessionMode.PairCode;
    public IEnumerable<Endpoint> Targets => _targets.Select(t => t.Address).OfType<Endpoint>();

    /// <summary>Client (dialer).</summary>
    public PeerSession(NearclipNode node, SessionMode mode, IReadOnlyList<DialCandidate> targets, GroupKeys? handover = null)
    {
        _node = node;
        _targets = targets;
        Handover = handover;
        Role = SessionRole.Client;
        Mode = mode;
        Phase = SessionPhase.Connecting;
        // On the networks the one that answers first decides.
        if (targets is [{ Route: PeerRoute.Nearby }]) Route = PeerRoute.Nearby;
    }

    /// <summary>Server (accepted connection).</summary>
    /// <param name="relayed">What it runs over when a bridge on this device passes it on.</param>
    public PeerSession(NearclipNode node, Socket accepted, PeerRoute? relayed = null)
    {
        _node = node;
        _targets = [];
        _socket = accepted;
        Role = SessionRole.Server;
        Mode = SessionMode.None;
        Phase = SessionPhase.AwaitHello;
        RemoteHost = Dialer.RemoteHost(accepted);
        IsRelayed = relayed is not null;
        Route = relayed ?? (TailnetAddress.Contains(RemoteHost) ? PeerRoute.Remote : PeerRoute.Lan);
        Dialer.Configure(accepted);
    }

    static string ModeName(SessionMode m) => m switch
    {
        SessionMode.Member => "member",
        SessionMode.PairQr => "pair-qr",
        SessionMode.PairCode => "pair-code",
        _ => "",
    };

    // ---------------------------------------------------------------- lifecycle (node queue)

    public void Start()
    {
        if (Role == SessionRole.Server)
        {
            StartIo();
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var (socket, winner) = await Dialer.RaceAsync(_targets, TimeSpan.FromSeconds(6), _cts.Token).ConfigureAwait(false);
                _node.Q.Post(() =>
                {
                    if (_closed) { socket.Dispose(); return; }
                    _socket = socket;
                    DialedEndpoint = winner.Address;
                    Route = winner.Route;
                    Opened = DateTime.UtcNow;
                    RemoteHost = Dialer.RemoteHost(socket);
                    LocalPort = Dialer.LocalPort(socket);
                    StartIo();
                    Connected();
                });
            }
            catch (NearclipException e) { _node.Q.Post(() => Finish(e)); }
            catch (Exception e) { _node.Q.Post(() => Finish(NearclipException.Io(e.Message))); }
        });
    }

    void StartIo()
    {
        var socket = _socket!;
        var stream = new NetworkStream(socket, ownsSocket: false);
        _readTask = Task.Run(() => ReadLoop(stream));
        _ = Task.Run(() => WriteLoop(socket, stream));
    }

    async Task ReadLoop(NetworkStream stream)
    {
        try
        {
            while (true)
            {
                var frame = await Framing.ReadAsync(stream, _cts.Token).ConfigureAwait(false);
                if (frame is null)
                {
                    _node.Q.Post(() => Finish(null));
                    return;
                }
                // One after another: what comes in faster than it can be stored waits on the network and not in memory, and the app gets its answers in between.
                await _node.Q.InvokeAsync(() => Received(frame)).ConfigureAwait(false);
            }
        }
        catch (NearclipException e) { _node.Q.Post(() => Finish(e)); }
        catch (OperationCanceledException) { _node.Q.Post(() => Finish(null)); }
        catch (Exception e) { _node.Q.Post(() => Finish(NearclipException.Io(e.Message))); }
    }

    async Task WriteLoop(Socket socket, NetworkStream stream)
    {
        try
        {
            await foreach (var f in _outbox.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await stream.WriteAsync(f.Bytes).ConfigureAwait(false);
                var left = Interlocked.Add(ref _queued, -f.Bytes.Length);
                if (left < NearclipNode.BacklogBytes && left + f.Bytes.Length >= NearclipNode.BacklogBytes) _node.Q.Post(() => _node.SendBacklog(this));
                if (f.CloseAfter) _node.Q.Post(() => Finish(null));
            }
            // Orderly close: FIN after everything queued, then wait briefly for the peer to close its side.
            try { socket.Shutdown(SocketShutdown.Send); } catch (Exception) { }
            await Task.WhenAny(_readTask, Task.Delay(2000)).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            _node.Q.Post(() => Finish(NearclipException.Io(e.Message)));
        }
        finally
        {
            DisposeSocket();
            _drained.TrySetResult();
        }
    }

    void DisposeSocket()
    {
        if (Interlocked.Exchange(ref _socketDisposed, 1) != 0) return;
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        try { _socket?.Dispose(); } catch (Exception) { }
    }

    /// <summary>Marks the session closed (queued frames are still flushed) and tells the node.</summary>
    void Finish(NearclipException? error)
    {
        if (_closed) return;
        _closed = true;
        CloseError ??= error;
        Phase = SessionPhase.Closed;
        _outbox.Writer.TryComplete();
        if (_socket is null)
        {
            DisposeSocket();
            _drained.TrySetResult();
        }
        else
        {
            _ = Task.Delay(4000).ContinueWith(_ => DisposeSocket(), TaskScheduler.Default);
        }
        _send?.Dispose();
        _eph.Dispose();
        if (OnPairResult is { } cb)
        {
            OnPairResult = null;
            cb(new PairOutcome(null, CloseError ?? NearclipException.Io("connection closed")));
        }
        _node.SessionClosed(this);
        PendingBlobs.Clear();
    }

    public void Close() => Finish(null);

    public void Fail(NearclipException error)
    {
        CloseError ??= error;
        Finish(error);
    }

    public void Tick(DateTime now)
    {
        if (_closed || Phase == SessionPhase.Connecting) return;
        if (Phase == SessionPhase.Established && Handover is null && !AwaitsKey)
        {
            if (now - LastSent >= TimeSpan.FromSeconds(15)) SendJson(Simple("ping"));
            if (now - LastReceived >= Silence) Fail(NearclipException.TimedOut());
        }
        else
        {
            var limit = IsPairing ? TimeSpan.FromSeconds(150) : TimeSpan.FromSeconds(15);
            if (now - Opened >= limit) Fail(NearclipException.TimedOut());
        }
    }

    // ---------------------------------------------------------------- identities (PROTOCOL.md §16.2)

    /// <summary>Shows the peer who this device is.</summary>
    public string ProofOf(KeyPair identity) => identity.Proof(_peerEph, _transcript);

    /// <summary>Whether the peer has shown that it is the device with this identity.</summary>
    public bool Shows(string identity) => _peerProof is { } shown && B64u.Decode(identity) is { } key && B64u.Decode(_eph.Proof(key, _transcript)) is { } right &&
        CryptographicOperations.FixedTimeEquals(shown, right);

    // ---------------------------------------------------------------- sending (node queue)

    void Enqueue(byte[] payload, bool thenClose)
    {
        if (_closed || _closing) return;
        byte[] frame;
        try { frame = Framing.Encode(payload); }
        catch (NearclipException e) { _node.LogMessage("dropping frame: " + e.Message); return; }
        LastSent = DateTime.UtcNow;
        if (thenClose) _closing = true;
        Interlocked.Add(ref _queued, frame.Length);
        _outbox.Writer.TryWrite(new OutFrame(frame, thenClose));
    }

    public void SendPlain(byte[] bytes, bool thenClose = false) => Enqueue(bytes, thenClose);

    public void SendJson(byte[] json, bool thenClose = false)
    {
        if (_send is null) return;
        if (json.Length + 17 > Wire.MaxFrame) { _node.LogMessage("message too large to send"); return; }
        var plain = new byte[json.Length + 1];
        plain[0] = Wire.TypeJson;
        json.CopyTo(plain, 1);
        SendEncrypted(plain, thenClose);
    }

    public void SendChunk(string clipId, uint index, ReadOnlySpan<byte> data)
    {
        var plain = new byte[1 + 36 + 4 + data.Length];
        plain[0] = Wire.TypeChunk;
        Encoding.ASCII.GetBytes(clipId, plain.AsSpan(1, 36));
        BinaryPrimitives.WriteUInt32BigEndian(plain.AsSpan(37, 4), index);
        data.CopyTo(plain.AsSpan(41));
        SendEncrypted(plain, false);
    }

    void SendEncrypted(byte[] plain, bool thenClose)
    {
        if (_send is null || _closed || _closing) return;
        Enqueue(_send.Seal(plain), thenClose);
    }

    /// <summary>The peer answers when it has everything that was sent before (PROTOCOL.md §3).</summary>
    public void AskForPong()
    {
        AwaitsPong = true;
        SendJson(Simple("ping"));
    }

    /// <summary>Sends <c>bye</c> (if keys exist) and closes after it is written.</summary>
    public void Bye(string reason)
    {
        if (_send is not null && !_closing && !_closed) SendJson(WireJson.Bye(reason), thenClose: true);
        else if (!_closing) Close();
    }

    // ---------------------------------------------------------------- handshake (node queue)

    void Connected()
    {
        if (Role != SessionRole.Client) return;
        var id = _node.DeviceId;
        _myHello = Mode switch
        {
            SessionMode.Member => HelloMember(id, Tag, _eph.PublicX963, _myNonce),
            SessionMode.PairQr => HelloPairQr(id, _eph.PublicX963, _myNonce),
            _ => HelloPairCodeJoiner(id, _eph.PublicX963, _node.DeviceName, _node.Platform),
        };
        Phase = SessionPhase.AwaitHello;
        SendPlain(_myHello);
    }

    void Received(byte[] frame)
    {
        if (_closed || Detached) return;
        LastReceived = DateTime.UtcNow;
        try
        {
            if (_recv is not null) ReceivedEncrypted(frame);
            else ReceivedPlain(frame);
        }
        catch (NearclipException e) { Fail(e); }
        catch (Exception e) { Fail(NearclipException.Protocol(e.Message)); }
    }

    static JsonDocument ParseJson(ReadOnlyMemory<byte> bytes)
    {
        try { return JsonDocument.Parse(bytes); }
        catch (JsonException) { throw NearclipException.Protocol("bad json"); }
    }

    void ReceivedPlain(byte[] frame)
    {
        using var doc = ParseJson(frame);
        var o = doc.RootElement;
        var t = Str(o, "t") ?? throw NearclipException.Protocol("bad handshake frame");
        if (t == "error") throw NearclipException.Remote(Str(o, "code") ?? "error");
        switch (Role, Phase)
        {
            case (SessionRole.Client, SessionPhase.AwaitHello): ClientHello(o, frame); break;
            case (SessionRole.Server, SessionPhase.AwaitHello): ServerHello(o, frame); break;
            case (SessionRole.Client, SessionPhase.AwaitNonce): ClientNonce(o); break;
            case (SessionRole.Server, SessionPhase.AwaitNonce): ServerNonce(o); break;
            default: throw NearclipException.Protocol("unexpected " + t);
        }
    }

    (string Mode, string Id, byte[] E) ParseHello(JsonElement o)
    {
        if (Str(o, "t") != "hello") throw NearclipException.Protocol("expected hello");
        if (Long(o, "v") != 1) throw NearclipException.Remote("version");
        var mode = Str(o, "mode");
        var id = Ids.Norm(Str(o, "id"));
        var e = B64u.Decode(Str(o, "e"));
        if (mode is null || id.Length == 0 || e is null || !NcCrypto.IsValidPublicKey(e))
            throw NearclipException.Protocol("malformed hello");
        if (id == _node.DeviceId) throw NearclipException.Protocol("hello from self");
        return (mode, id, e);
    }

    void InstallKeys(byte[] okm)
    {
        var c2s = okm[..32];
        var s2c = okm[32..64];
        _send = new FrameCipher(Role == SessionRole.Client ? c2s : s2c);
        _recv = new FrameCipher(Role == SessionRole.Client ? s2c : c2s);
    }

    static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    void ClientHello(JsonElement o, byte[] frame)
    {
        var h = ParseHello(o);
        if (h.Mode != ModeName(Mode)) throw NearclipException.Protocol("mode mismatch");
        GotPeerHello = true;
        PeerId = h.Id;
        _peerHello = frame;
        _peerEph = h.E;
        switch (Mode)
        {
            case SessionMode.Member:
            {
                if (Str(o, "gt") != Tag) throw NearclipException.Remote("group_mismatch");
                _transcript = NcCrypto.Sha256(_myHello, frame);
                var z = _eph.SharedSecret(h.E);
                InstallKeys(NcCrypto.Hkdf(z, Handover?.Auth ?? _node.AuthKey, Cat(Utf8.Bytes("nearclip-session"), _transcript), 64));
                Phase = SessionPhase.Established;
                _node.SessionEstablished(this);
                break;
            }
            case SessionMode.PairQr:
            {
                var secret = PairSecret ?? throw NearclipException.Protocol("no ticket secret");
                var th = NcCrypto.Sha256(_myHello, frame);
                var z = _eph.SharedSecret(h.E);
                InstallKeys(NcCrypto.Hkdf(z, secret, Cat(Utf8.Bytes("nearclip-pair-qr"), th), 64));
                Sas = NcCrypto.Sas(th);
                SendPairRequest();
                break;
            }
            default:
            {
                var c = B64u.Decode(Str(o, "c"));
                if (c is not { Length: 32 }) throw NearclipException.Protocol("missing commitment");
                _commitment = c;
                PeerName = Str(o, "nm");
                PeerPlatform = Str(o, "pf");
                Phase = SessionPhase.AwaitNonce;
                SendPlain(PairNonce(_myNonce));
                break;
            }
        }
    }

    void ClientNonce(JsonElement o)
    {
        var ns = Str(o, "t") == "pair_nonce" ? B64u.Decode(Str(o, "n")) : null;
        if (ns is null || ns.Length == 0) throw NearclipException.Protocol("expected pair_nonce");
        var expected = NcCrypto.Commitment(_peerEph, _eph.PublicX963, ns);
        if (_commitment is null || !CryptographicOperations.FixedTimeEquals(expected, _commitment))
            throw NearclipException.Remote("commit");
        var th = NcCrypto.Sha256(_myHello, _peerHello, _myNonce, ns);
        var z = _eph.SharedSecret(_peerEph);
        Sas = NcCrypto.Sas(th);
        InstallKeys(NcCrypto.Hkdf(z, Utf8.Bytes("nearclip-pair-code"), th, 64));
        SendPairRequest();
    }

    void SendPairRequest()
    {
        var start = _node.PairingStartWith(PeerId!);
        var offer = start == PairingStart.Offer;
        LocalGroup = _node.Roster(PeerId);
        OfferedGroup = offer ? _node.GroupId : null;
        _askedWithGroup = start == PairingStart.Ask;
        Phase = offer ? SessionPhase.AwaitOfferReply : SessionPhase.AwaitPairResult;
        if (Mode == SessionMode.PairCode || offer) _node.JoinerGotCode(this);
        SendJson(PairRequest(_node.OwnRecord with { HistoryToken = offer ? null : HistoryToken, Removed = false }, offer,
            start == PairingStart.Join ? null : LocalGroup, start == PairingStart.Join ? null : _node.GroupId));
    }

    void ServerHello(JsonElement o, byte[] frame)
    {
        if (Str(o, "t") == "hello" && Long(o, "v") != 1)
        {
            SendPlain(Error("version"), thenClose: true);
            return;
        }
        (string Mode, string Id, byte[] E) h;
        try { h = ParseHello(o); }
        catch (NearclipException e) when (e.Detail != "hello from self")
        {
            SendPlain(Error("bad_request"), thenClose: true);
            return;
        }
        GotPeerHello = true;
        PeerId = h.Id;
        _peerHello = frame;
        _peerEph = h.E;
        // Anybody who is close can connect over Bluetooth. It is only for members (§16.10).
        if (Route == PeerRoute.Nearby && h.Mode != "member")
        {
            SendPlain(Error("bad_request"), thenClose: true);
            return;
        }
        switch (h.Mode)
        {
            case "member":
            {
                Mode = SessionMode.Member;
                var tag = Str(o, "gt") ?? "";
                if (tag != _node.GroupTag) Handover = _node.HandoverKeys(h.Id).FirstOrDefault(k => k.Tag == tag);
                if (tag != _node.GroupTag && Handover is null)
                {
                    SendPlain(Error("group_mismatch"), thenClose: true);
                    return;
                }
                _myHello = HelloMember(_node.DeviceId, tag, _eph.PublicX963, _myNonce);
                SendPlain(_myHello);
                _transcript = NcCrypto.Sha256(frame, _myHello);
                var z = _eph.SharedSecret(h.E);
                InstallKeys(NcCrypto.Hkdf(z, Handover?.Auth ?? _node.AuthKey, Cat(Utf8.Bytes("nearclip-session"), _transcript), 64));
                Phase = SessionPhase.Established;
                _node.SessionEstablished(this);
                break;
            }
            case "pair-qr":
            {
                Mode = SessionMode.PairQr;
                var secret = _node.CurrentTicketSecret();
                if (secret is null)
                {
                    SendPlain(Error("no_ticket"), thenClose: true);
                    return;
                }
                PairSecret = secret;
                _myHello = HelloPairQr(_node.DeviceId, _eph.PublicX963, _myNonce);
                SendPlain(_myHello);
                var th = NcCrypto.Sha256(frame, _myHello);
                var z = _eph.SharedSecret(h.E);
                InstallKeys(NcCrypto.Hkdf(z, secret, Cat(Utf8.Bytes("nearclip-pair-qr"), th), 64));
                Sas = NcCrypto.Sas(th);
                Phase = SessionPhase.AwaitPairRequest;
                break;
            }
            case "pair-code":
            {
                Mode = SessionMode.PairCode;
                PeerName = Str(o, "nm");
                PeerPlatform = Str(o, "pf");
                if (!_node.ReserveCodePairing(this))
                {
                    SendPlain(Error("busy"), thenClose: true);
                    return;
                }
                var commit = NcCrypto.Commitment(_eph.PublicX963, h.E, _myNonce);
                _myHello = HelloPairCodeInviter(_node.DeviceId, _eph.PublicX963, commit, _node.DeviceName, _node.Platform);
                SendPlain(_myHello);
                Phase = SessionPhase.AwaitNonce;
                break;
            }
            default:
                SendPlain(Error("bad_request"), thenClose: true);
                break;
        }
    }

    void ServerNonce(JsonElement o)
    {
        var nc = Str(o, "t") == "pair_nonce" ? B64u.Decode(Str(o, "n")) : null;
        if (nc is null || nc.Length == 0) throw NearclipException.Protocol("expected pair_nonce");
        SendPlain(PairNonce(_myNonce));
        var th = NcCrypto.Sha256(_peerHello, _myHello, nc, _myNonce);
        var z = _eph.SharedSecret(_peerEph);
        Sas = NcCrypto.Sas(th);
        InstallKeys(NcCrypto.Hkdf(z, Utf8.Bytes("nearclip-pair-code"), th, 64));
        Phase = SessionPhase.AwaitPairRequest;
    }

    // ---------------------------------------------------------------- encrypted stream (node queue)

    void ReceivedEncrypted(byte[] frame)
    {
        byte[] plain;
        try { plain = _recv!.Open(frame); }
        catch (NearclipException)
        {
            if (Mode == SessionMode.PairQr && Role == SessionRole.Server) _node.TicketDecryptFailed();
            throw;
        }
        if (plain.Length == 0) return;
        switch (plain[0])
        {
            case Wire.TypeJson:
                HandleJson(plain.AsMemory(1));
                break;
            case Wire.TypeChunk:
                if (Phase != SessionPhase.Established || !ReceivedWelcome || plain.Length <= 41) return;
                var clipId = Encoding.ASCII.GetString(plain, 1, 36).ToLowerInvariant();
                var index = BinaryPrimitives.ReadUInt32BigEndian(plain.AsSpan(37, 4));
                _node.SessionChunk(this, clipId, index, plain.AsMemory(41));
                break;
        }
    }

    void HandleJson(ReadOnlyMemory<byte> json)
    {
        using var doc = ParseJson(json);
        var o = doc.RootElement;
        var t = Str(o, "t") ?? throw NearclipException.Protocol("message without t");
        switch (Phase)
        {
            case SessionPhase.AwaitPairRequest:
            {
                if (t is not ("pair_offer" or "pair_request") || ReadMember(Prop(o, "device") ?? default) is not { } rec)
                    throw NearclipException.Protocol("expected pair_request");
                var roster = ReadMembers(o, "roster");
                var theirs = Str(o, "group") is { } g0 ? Ids.Norm(g0) : null;
                // A request that lists other devices of another group is an offer: joining here would cut them off (§5.3).
                ReceivedOffer = t == "pair_offer" || (theirs is not null && theirs != _node.GroupId && roster.Count > 1);
                if (ReceivedOffer)
                {
                    Rejoining = theirs == _node.GroupId;
                    LocalGroup = _node.Roster(PeerId);
                    OtherGroup = roster.Where(m => m.Id != _node.DeviceId).ToList();
                    Merging = !Rejoining && LocalGroup.Count > 1;
                }
                PeerRecord = rec with { Id = PeerId ?? rec.Id };
                if (Mode == SessionMode.PairQr && ReceivedOffer)
                {
                    if (!Merging) { SendJson(Error("invite_here"), thenClose: true); return; }
                    if (!_node.ReserveQrMerge(this)) { SendJson(Error("busy"), thenClose: true); return; }
                }
                if (Mode == SessionMode.PairQr && !ReceivedOffer)
                {
                    _node.InviterAccept(this);
                }
                else
                {
                    Phase = SessionPhase.AwaitDecision;
                    _node.InviterPrompt(this);
                }
                break;
            }
            case SessionPhase.AwaitOfferReply:
            case SessionPhase.AwaitPairResult:
                switch (t)
                {
                    case "pair_request" when Phase == SessionPhase.AwaitOfferReply || _askedWithGroup:
                        if (ReadMember(Prop(o, "device") ?? default) is not { HistoryToken: not null } joiner)
                            throw NearclipException.Protocol("expected fresh joiner");
                        OfferedGroup ??= _node.GroupId;
                        OtherGroup = ReadMembers(o, "roster");
                        Merging = OtherGroup.Count != 0;
                        if (Merging && !_node.ValidMerge(this)) throw NearclipException.Remote("group_changed");
                        PeerRecord = joiner with { Id = PeerId! };
                        Phase = SessionPhase.ConfirmOffer;
                        _node.JoinerGotCode(this);
                        break;
                    case "pair_accept" when Phase == SessionPhase.AwaitPairResult:
                    {
                        var g = Prop(o, "group") ?? default;
                        var gid = Ids.Norm(Str(g, "id"));
                        var key = B64u.Decode(Str(g, "key"));
                        var dev = ReadMember(Prop(o, "device") ?? default);
                        if (gid.Length == 0 || key is not { Length: 32 } || dev is null) throw NearclipException.Protocol("bad pair_accept");
                        var info = new PairAcceptInfo(gid, key, dev with { Id = PeerId ?? dev.Id }, ReadMembers(o, "members"));
                        var cb = OnPairResult;
                        OnPairResult = null;
                        cb?.Invoke(new PairOutcome(info, null));
                        Close();
                        break;
                    }
                    case "pair_decline":
                        Fail(NearclipException.Remote("declined"));
                        break;
                    case "error":
                        Fail(NearclipException.Remote(Str(o, "code") ?? "error"));
                        break;
                    default:
                        throw NearclipException.Protocol("unexpected " + t);
                }
                break;
            case SessionPhase.Established:
                switch (t)
                {
                    case "ping": SendJson(Simple("pong")); return;
                    case "pong":
                        if (!AwaitsPong) return;
                        AwaitsPong = false;
                        _node.SendBacklog(this);
                        return;
                    case "bye":
                        _node.SessionBye(this, Str(o, "reason") ?? "shutdown");
                        Close();
                        return;
                }
                if (!ReceivedWelcome)
                {
                    if (t != "welcome" || ReadMember(Prop(o, "device") ?? default) is not { } dev)
                        throw NearclipException.Protocol("expected welcome");
                    ReceivedWelcome = true;
                    PeerRecord = dev with { Id = PeerId ?? dev.Id };
                    _peerProof = B64u.Decode(Str(o, "proof"));
                    PeerTag = Str(o, "gt");
                    HasMoved = Bool(o, "moved") == true;
                    SupportsPolicies = HasFeature(o, "policy1");
                    SupportsFreshHistory = HasFeature(o, "freshhistory1");
                    SupportsClipReceipts = HasFeature(o, "clipreceipt1");
                    SupportsFileWindow = HasFeature(o, "filewindow1");
                    SupportsFiles = HasFeature(o, "file1");
                    SupportsMerge = HasFeature(o, "merge1");
                    SupportsRekey = HasFeature(o, "rekey1");
                    SupportsClear = HasFeature(o, "clear1");
                    SupportsReceipt2 = HasFeature(o, "receipt2");
                    SupportsPins = HasFeature(o, "pin1");
                    SupportsFileClips = HasFeature(o, "fileclip1");
                    SupportsOpen = HasFeature(o, "open1");
                    SupportsStatus = HasFeature(o, "status1");
                    SupportsImageText = HasFeature(o, "imgtext1");
                    SupportsFolders = HasFeature(o, "folder1");
                    SupportsTitles = HasFeature(o, "title1");
                    SupportsRules = HasFeature(o, "rules1");
                    SupportsKeywords = HasFeature(o, "keyword1");
                    // Both wait for a network (§16.10).
                    SupportsLinkPictures = HasFeature(o, "linkpic1") && Route != PeerRoute.Nearby;
                    SupportsDays = HasFeature(o, "days1") && Route != PeerRoute.Nearby;
                    SupportsFolderRules = HasFeature(o, "autofolder1");
                    _node.SessionWelcome(this, PeerRecord, ReadMembers(o, "members"), ReadEndpoints(o, "addrs"));
                    return;
                }
                _node.SessionMessage(this, t, o);
                break;
            default:
                throw NearclipException.Protocol("unexpected " + t);
        }
    }
}
