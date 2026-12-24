using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>Battery levels (PROTOCOL.md §13.3) and the connection check (§13.6).</summary>
public sealed partial class NearclipNode
{
    BatteryStatus? _battery;
    /// <summary>Levels of connected members.</summary>
    readonly Dictionary<string, BatteryStatus> _batteries = new();

    /// <summary>This device's battery level, null without a battery. The engine decides when the others hear of it.</summary>
    public void SetBattery(int? level, bool charging) => Q.Post(() =>
    {
        _battery = level is >= 0 and <= 100 ? new BatteryStatus(level.Value, charging) : null;
        foreach (var s in _online.Values.ToList()) SendBattery(s);
    });

    /// <summary>Sends the level when it is due: once per session, then when charging changed or the level moved by 5, at most
    /// once a minute. The tick calls it again for a change that has to wait.</summary>
    void SendBattery(PeerSession s)
    {
        if (_battery is not { } battery || !s.IsMember || !s.SupportsStatus) return;
        var now = Now();
        if (s.SentBattery is var (sent, at) &&
            ((battery.Charging == sent.Charging && Math.Abs(battery.Level - sent.Level) < 5) || now - at is >= 0 and < 60_000)) return;
        s.SentBattery = (battery, now);
        s.SendJson(Status(battery));
    }

    void HandleStatus(JsonElement o, PeerSession s)
    {
        if (!s.SupportsStatus || !IsRegistered(s) || Long(o, "battery") is not ({ } level and >= 0 and <= 100)) return;
        var battery = new BatteryStatus((int)level, Bool(o, "charging") ?? false);
        if (_batteries.GetValueOrDefault(s.PeerId!) == battery) return;
        _batteries[s.PeerId!] = battery;
        Emit(new NodeEvent.PeerStatus(s.PeerId!, battery));
    }

    /// <summary>The session with this peer is the one everything goes over (§4.4).</summary>
    bool IsRegistered(PeerSession s) => s.PeerId is { } id && _online.GetValueOrDefault(id) == s;

    /// <summary>A member is no longer connected: its battery level goes, and it will not answer any more.</summary>
    void ForgetSession(string id)
    {
        foreach (var ask in _asked.Where(kv => kv.Value.Peer == id).Select(kv => kv.Key).ToList()) FinishOpen(ask, OpenResult.Failed);
        if (_batteries.Remove(id)) Emit(new NodeEvent.PeerStatus(id, null));
    }

    // ================================================================ connection check (§13.6)

    static readonly TimeSpan CheckTime = TimeSpan.FromSeconds(6);

    sealed class ConnectionCheck
    {
        public TaskCompletionSource<IReadOnlyList<MemberCheck>> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Members that answered <c>group_mismatch</c>.</summary>
        public HashSet<string> Mismatched { get; } = [];
    }

    ConnectionCheck? _check;

    /// <summary>Dials every member that is not connected and says what it found, once all are connected or after 6 seconds.
    /// A second call joins a check that is running.</summary>
    public Task<IReadOnlyList<MemberCheck>> CheckConnectionsAsync() => Q.Invoke(() =>
    {
        if (_check is { } running) return running.Done.Task;
        var check = _check = new ConnectionCheck();
        var dials = _running && !_paused;
        if (dials)
        {
            _backoff.Clear();
            foreach (var m in Roster().Where(m => m.Id != DeviceId && !_online.ContainsKey(m.Id))) DialNow(m.Id);
            Q.After(CheckTime, () => { if (_check == check) EndCheck(); });
        }
        if (!dials || AllConnected) EndCheck();
        return check.Done.Task;
    });

    bool AllConnected => _store.Members.Values.All(m => m.Removed || m.Id == DeviceId || _online.ContainsKey(m.Id));

    void EndCheck()
    {
        if (_check is not { } check) return;
        _check = null;
        var repair = RepairStates();
        var waiting = WaitingMembers();
        check.Done.SetResult(Roster().Where(m => m.Id != DeviceId).Select(m =>
            _online.TryGetValue(m.Id, out var s) ? new MemberCheck(m.Id, MemberState.Connected, s.Route)
            : new MemberCheck(m.Id, waiting.Contains(m.Id) ? MemberState.Waiting
                : repair.ContainsKey(m.Id) || check.Mismatched.Contains(m.Id) ? MemberState.Pairing
                : _discovered.TryGetValue(m.Id, out var d) && d.Gt == GroupTag ? MemberState.Blocked : MemberState.Missing)).ToList());
    }
}
