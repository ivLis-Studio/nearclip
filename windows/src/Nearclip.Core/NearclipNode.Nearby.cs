using System.Net;
using System.Net.Sockets;

namespace Nearclip.Core;

/// <summary>Members that are close but share no network (PROTOCOL.md §16.10). The app looks for them over Bluetooth, tells them that this device is there and carries the bytes. Between it and the engine there
/// are connections of the loopback address, like those of the tailnet (§10.1).</summary>
public sealed partial class NearclipNode
{
    /// <summary>Bluetooth starts this much later than the networks.</summary>
    static readonly TimeSpan NearbyDelay = TimeSpan.FromSeconds(2);
    /// <summary>So long after it was seen last a member still counts as close.</summary>
    static readonly TimeSpan NearbyMemory = TimeSpan.FromSeconds(30);
    /// <summary>Of two devices that have just seen each other the one with the greater id lets the other one call first (§4.5). Two connections at once are a burden for Bluetooth.</summary>
    static readonly TimeSpan NearbyTurn = TimeSpan.FromSeconds(3);
    /// <summary>A member that calls over Bluetooth has lost its connection on a network. This one ends when nobody answers on it for so long, and does not wait for the silence of §3.</summary>
    static readonly TimeSpan NearbyProof = TimeSpan.FromSeconds(5);
    /// <summary>The largest text or image that goes over it, in bytes, how many clips an inventory lists, and how long after it was copied something still goes.</summary>
    internal const int NearbyLimit = 200_000;
    internal const int NearbyClips = 20;
    internal const long NearbyAgeMs = 3_600_000;
    const int NearbyPiece = 16_384;

    /// <summary>Where the bridge of the app listens, and the word that lets the engine in. Null while it is off.</summary>
    (int Port, string Token)? _nearby;
    /// <summary>Hears who it was that the bridge has connected: the port of this side and the member. Without a tag nobody knows that before.</summary>
    Action<int, string>? _nearbyMet;
    /// <summary>Takes the connections that others open.</summary>
    Socket? _nearbyListener;
    CancellationTokenSource? _nearbyCts;
    /// <summary>The members that were seen, each since when and when the last time.</summary>
    readonly Dictionary<string, (TimeSpan Since, TimeSpan Last)> _nearbySeen = new();

    // ================================================================ for the app

    /// <summary>What to offer and to look for now. Null while syncing is paused or there is no other device.</summary>
    public NearbyPlan? PlanNearby() => Q.Invoke(() =>
    {
        var others = Roster(DeviceId).Select(m => m.Id).ToList();
        return !_running || _paused || others.Count == 0 ? null
            : NearbyPlan.For(GroupKey, Now(), DeviceId, others, others.Where(id => !_online.ContainsKey(id)).ToHashSet(),
                _online.Where(o => o.Value.Route == PeerRoute.Nearby).Select(o => o.Key).ToHashSet());
    });

    /// <summary>Connects the bridge, which listens on a port of the loopback address, or takes it away. Returns the port for the connections that others open.</summary>
    internal int SetNearby((int Port, string Token)? bridge, Action<int, string>? met = null) => _disposed ? 0 : Q.Invoke(() =>
    {
        StopNearby();
        if (bridge is null) return 0;
        (_nearby, _nearbyMet) = (bridge, met);
        var listener = _nearbyListener = BindLoopback();
        var cts = _nearbyCts = new CancellationTokenSource();
        _ = Task.Run(() => AcceptLoop(listener, client => Q.Post(() => Accept(client, PeerRoute.Nearby)), cts.Token));
        return ((IPEndPoint)listener.LocalEndPoint!).Port;
    });

    void StopNearby()
    {
        _nearbyCts?.Cancel();
        _nearbyListener?.Dispose();
        (_nearby, _nearbyMet, _nearbyListener, _nearbyCts) = (null, null, null, null);
        _nearbySeen.Clear();
        foreach (var s in _sessions.Where(s => s.Route == PeerRoute.Nearby).ToList()) s.Close();
    }

    /// <summary>A member was seen. One that has just come close is dialed as if it had been discovered on a network (§4.5).</summary>
    public void NoteNearby(string id) => Q.Post(() =>
    {
        if (_nearby is null || !IsActive(id)) return;
        var (isNew, now) = (!IsClose(id), Clock.Running);
        _nearbySeen[id] = (isNew ? now : _nearbySeen[id].Since, now);
        if (!isNew || _online.ContainsKey(id)) return;
        if (CallsFirst(id)) Dial();
        else Q.After(NearbyTurn, Dial);

        void Dial()
        {
            if (!IsClose(id) || _online.ContainsKey(id)) return;
            _backoff.Remove(id);
            DialMember(id, DialCandidates(id));
        }
    });

    // ================================================================ ways to a member

    bool IsClose(string id) => _nearbySeen.TryGetValue(id, out var seen) && Clock.Running - seen.Last <= NearbyMemory;

    bool CallsFirst(string id) => string.CompareOrdinal(DeviceId, id) < 0;

    /// <summary>Connected on a network. A member that is only connected over Bluetooth is still dialed there.</summary>
    bool IsConnected(string id) => _online.GetValueOrDefault(id) is { Route: not PeerRoute.Nearby };

    IEnumerable<DialCandidate> NearbyCandidates(string id)
    {
        if (_nearby is var (port, token) && IsClose(id) && !_online.ContainsKey(id) && (CallsFirst(id) || Clock.Running - _nearbySeen[id].Since >= NearbyTurn))
            yield return new DialCandidate(new Endpoint("127.0.0.1", port), null, $"NCBT1 {token} {id}\n", Route: PeerRoute.Nearby);
    }

    /// <summary>Dials over Bluetooth, unless that is being done already or there is a connection by now.</summary>
    void DialNearby(string id, IReadOnlyList<DialCandidate> targets, GroupKeys? handover)
    {
        if (!_running || _paused || !IsActive(id)) return;
        // Another one can have answered in its place. Then it is still missing.
        if (_sessions.Any(s => !s.IsClosing && (s.PeerId == id || s is { Route: PeerRoute.Nearby, PeerId: null } && s.ExpectedPeerId == id))) return;
        Dial(id, targets, handover);
    }

    /// <summary>Asks whether somebody is still at the other end. A connection on which nobody answers is over.</summary>
    void Prove(PeerSession s)
    {
        var asked = DateTime.UtcNow;
        s.SendJson(WireJson.Simple("ping"));
        Q.After(NearbyProof, () => { if (!s.IsClosing && s.LastReceived < asked) s.Fail(NearclipException.TimedOut()); });
    }

    // ================================================================ what goes over it

    /// <summary>A larger clip would take minutes. It follows on the next network, like all that is known about it.</summary>
    static bool FitsNearby(Clip c) => (c.IsImage ? c.Size ?? 0 : Utf8.Count(c.Text)) <= NearbyLimit;

    /// <summary>Only what was copied in the last hour, also when it is passed on from another device. History would keep new copies waiting.</summary>
    bool IsRecentFor(PeerSession s, long order) => s.Route != PeerRoute.Nearby || order >= Now() - NearbyAgeMs;

    /// <summary>The formats of a text go along when all of it stays small.</summary>
    static Clip ForNearby(Clip c) => Utf8.Count(c.Text) + Utf8.Count(c.Html) + Utf8.Count(c.Rtf) <= NearbyLimit ? c : c with { Html = null, Rtf = null };
}
