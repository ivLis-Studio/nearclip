using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>What a device still gets of the history of another one, a few days at a time (PROTOCOL.md §16.3). It lives as long as the session.</summary>
/// <param name="all">What the other device has in all. Null: the user asked for its history.</param>
internal sealed class HistoryCatchUp(string? all)
{
    public string? All { get; } = all;
    /// <summary>Days that have not been looked at, the newest first, each with the number of clips that seem to be missing of it. Null until the answer is here.</summary>
    public Queue<(DayDigest Day, int Missing)>? Left { get; set; }
    /// <summary>The ones that are being looked at. <see cref="Open"/>: not all of their clips are named yet.</summary>
    public List<(DayDigest Day, int Missing)> Asked { get; set; } = [];
    public HashSet<long> Open { get; } = [];
    /// <summary>Clips of them that are missing here, those that were requested and have not come, and those that came and that the app has not heard of.</summary>
    public List<string> Wanted { get; } = [];
    public HashSet<string> Coming { get; } = [];
    public List<StoredClip> Arrived { get; } = [];
    public int Received { get; set; }
    public DateTime Reported { get; set; }
    /// <summary>The user sees how far it is. Not when there was only something to compare.</summary>
    public bool IsShown { get; set; } = all is null;
    /// <summary>As far as it is known.</summary>
    public int Total => Received + Coming.Count + Asked.Where(d => Open.Contains(d.Day.Day)).Concat(Left ?? []).Sum(d => d.Missing);
}

/// <summary>The whole history between devices, day by day (PROTOCOL.md §16.3).</summary>
public sealed partial class NearclipNode
{
    static readonly TimeSpan HistoryReport = TimeSpan.FromMilliseconds(250);
    /// <summary>Clips that are requested at a time, twice as many as a history has: anybody can list millions.</summary>
    const int MostWanted = 2 * Wire.MaxHistoryTexts;
    /// <summary>What was compared to its end with each peer: the value for all of its history, and the days.</summary>
    readonly Dictionary<string, (string? All, Dictionary<long, string> Days)> _finished = new();

    /// <summary>Whether a clip is small enough to follow later. Images above 16 MiB are not for older versions (§6.2).</summary>
    static bool FitsCatchUp(StoredClip c, PeerSession s) => !c.Clip.IsImage || (c.Clip.Size ?? 0) <= (s.SupportsFiles ? AutomaticTransferLimit : Wire.MaxCatchUpImage);

    /// <summary>What a peer can get as history.</summary>
    IEnumerable<StoredClip> Offered(PeerSession s) => _store.History.Where(c => MayShare(c, s) && FitsCatchUp(c, s));

    static (string All, IReadOnlyList<DayDigest> Days) DigestOf(IEnumerable<StoredClip> clips) => HistoryDigest.Of(clips.Select(c => (c.Id, c.Clip.Ts)));

    /// <summary>For tests (§9): stores clips as if each had been copied at its time on its device. Nothing is sent.</summary>
    internal void Fill(IEnumerable<(Clip Clip, byte[]? Image)> items) => Q.Invoke(() =>
    {
        foreach (var (clip, image) in items)
        {
            var source = _store.Members.GetValueOrDefault(clip.Src);
            _store.Add(new StoredClip(Address(clip, clip.Ts), GroupId, false, clip.Ts, source?.Name, source?.Platform), image);
        }
        DropOld();
    });

    /// <summary>The same with short texts from here, spread evenly over the last days.</summary>
    internal void Fill(int count, int days)
    {
        var now = Now();
        Fill(Enumerable.Range(0, count).Select(i => (new Clip(Ids.New(), now - i * (days * Wire.DayMs / count), DeviceId, "text",
            Text: FormattableString.Invariant($"filled {i + 1} of {count}, {Ids.New()[..8]}")), (byte[]?)null)));
    }

    /// <summary>Gets the whole history of the connected devices, also on a device that joined without it. False: none of them can send it, and nothing changes.</summary>
    public bool GetWholeHistory() => Q.Invoke(() =>
    {
        var able = _online.Values.Where(s => s.IsMember && s.SupportsDays).ToList();
        if (able.Count == 0) return false;
        if (OwnRecord is { HistoryToken: not null } me)
        {
            me = me with { HistoryToken = null, UpdatedAt = TimeOfChange(me.UpdatedAt) };
            _store.Members[DeviceId] = me;
            _store.SaveSoon();
            foreach (var s in _online.Values.ToList()) s.SendJson(Members([me]));
            Emit(MembersEvent());
        }
        ForgetDeclined();
        foreach (var s in able) CompareHistory(new(null), s);
        return true;
    });

    // ================================================================ asked by another device

    void HandleWantDays(JsonElement o, PeerSession s)
    {
        if (!s.SupportsDays || !IsRegistered(s)) return;
        if (Prop(o, "list") is null)
        {
            s.Backlog.Then(() => s.SendJson(Days(DigestOf(Offered(s)).Days.Take(Wire.MaxDays))));
        }
        else
        {
            var list = Arr(o, "list").Take(Wire.DaysAtOnce).Select(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out var day) ? day : (long?)null).OfType<long>()
                .Distinct().OrderDescending().ToList();
            s.Backlog.Then(() => SendDays(list, s));
        }
        SendBacklog(s);
    }

    void SendDays(List<long> list, PeerSession s)
    {
        var now = Now();
        var clips = Offered(s).ToLookup(c => HistoryDigest.DayOf(c.Clip.Ts));
        foreach (var day in list)
        {
            var parts = clips[day].Select(c => EntryFor(c, s, now)).Chunk(Wire.MaxDayEntries).ToList();
            if (parts.Count == 0) parts.Add([]);
            for (var i = 0; i < parts.Count; i++) s.SendJson(Day(day, parts[i], last: i == parts.Count - 1));
        }
    }

    // ================================================================ looking for what is missing here

    /// <summary>Requests clips and goes on when all of them are out. At once when there are none, or when the peer is from before 1.9 and does not say when they are.</summary>
    void Request(List<string> ids, PeerSession s, Action then)
    {
        ids = ids.Take(MostWanted - s.Requested.Count).ToList();
        var mark = s.LastMark + 1;
        foreach (var id in ids) s.Requested[id] = mark;
        var messages = ids.Chunk(Wire.MaxWanted).ToList();
        for (var i = 0; i < messages.Count; i++) s.SendJson(Want(messages[i], s.SupportsDays && i == messages.Count - 1 ? mark : null));
        if (messages.Count == 0 || !s.SupportsDays)
        {
            then();
            return;
        }
        s.LastMark = mark;
        s.AfterMark[mark] = then;
    }

    void HandleWanted(JsonElement o, PeerSession s)
    {
        if (Long(o, "mark") is not { } mark || !s.AfterMark.Remove(mark, out var then)) return;
        // What has not come until now does not come: it is gone there, or was not for this device.
        foreach (var id in s.Requested.Where(r => r.Value <= mark).Select(r => r.Key).ToList()) s.Requested.Remove(id);
        then();
    }

    /// <summary>Looks for what is missing here, unless the peer has just the same, or what it had when that was done the last time. One device after another: they have much in
    /// common.</summary>
    void CompareHistory(HistoryCatchUp next, PeerSession s)
    {
        if (!s.SupportsDays || !IsRegistered(s)) return;
        if (_online.Values.Any(o => o.CatchUp is not null))
        {
            if (s.NextCatchUp is not { All: null }) s.NextCatchUp = next;
            return;
        }
        if (next.All is { } all && (_finished.GetValueOrDefault(s.PeerId!).All == all || DigestOf(Offered(s)).All == all)) return;
        s.CatchUp = next;
        if (next.IsShown) Report(s, next);
        s.SendJson(WantDays());
    }

    void CompareNext()
    {
        foreach (var s in _online.Values.ToList())
            if (s.NextCatchUp is { } next)
            {
                s.NextCatchUp = null;
                CompareHistory(next, s);
            }
    }

    void HandleDays(JsonElement o, PeerSession s)
    {
        if (s.CatchUp is not { Left: null } catchUp) return;
        var own = DigestOf(Offered(s)).Days.ToDictionary(d => d.Day);
        var finished = _finished.GetValueOrDefault(s.PeerId!).Days ?? [];
        // A day more: the clock of the device where something was copied can differ from this one.
        var kept = Math.Min(_store.KeptFrom(image: false, Now()), _store.KeptFrom(image: true, Now()));
        var first = kept > 0 ? HistoryDigest.DayOf(kept) - 1 : 0;
        catchUp.Left = new(Arr(o, "items").Take(Wire.MaxDays)
            .Select(x => Long(x, "d") is { } day && Long(x, "n") is { } n and > 0 && Str(x, "x") is { Length: <= 64 } digest ? new DayDigest(day, (int)Math.Min(n, MostWanted), digest) : null)
            .OfType<DayDigest>().DistinctBy(d => d.Day)
            .Where(d => d.Day >= first && own.GetValueOrDefault(d.Day)?.Digest != d.Digest && finished.GetValueOrDefault(d.Day) != d.Digest)
            .OrderByDescending(d => d.Day).Select(d => (d, Math.Max(0, d.Count - (own.GetValueOrDefault(d.Day)?.Count ?? 0)))));
        AskForDays(catchUp, s);
    }

    void AskForDays(HistoryCatchUp catchUp, PeerSession s)
    {
        var left = catchUp.Left!;
        catchUp.Asked = [];
        for (var clips = 0; left.TryPeek(out var next) && catchUp.Asked.Count < Wire.DaysAtOnce && (clips == 0 || clips + next.Day.Count <= Wire.ClipsAtOnce); clips += next.Day.Count)
            catchUp.Asked.Add(left.Dequeue());
        if (catchUp.Asked.Count == 0)
        {
            if (catchUp.All is not null) _finished[s.PeerId!] = (catchUp.All, _finished.GetValueOrDefault(s.PeerId!).Days ?? []);
            FinishCatchUp(catchUp, s);
            // The others look what is new. It was not passed on clip by clip (§6.1).
            if (catchUp.Received > 0)
                foreach (var other in _online.Values.ToList())
                    if (other != s && other.IsMember && other.SupportsDays) SendInventory(other);
            return;
        }
        catchUp.Open.UnionWith(catchUp.Asked.Select(d => d.Day.Day));
        s.SendJson(WantDays(catchUp.Asked.Select(d => d.Day.Day)));
    }

    void HandleDay(JsonElement o, PeerSession s)
    {
        if (s.CatchUp is not { } catchUp || Long(o, "d") is not { } day || !catchUp.Open.Contains(day)) return;
        var entries = ReadEntries(o);
        if (catchUp.Wanted.Count < MostWanted) catchUp.Wanted.AddRange(Compare(entries, s, ofDay: true));
        SendDetails(entries, s);
        if (Bool(o, "last") == true) catchUp.Open.Remove(day);
        if (catchUp.Open.Count == 0)
        {
            var wanted = catchUp.Wanted.Distinct().ToList();
            catchUp.Wanted.Clear();
            catchUp.Coming.UnionWith(wanted);
            if (wanted.Count > 0 && !catchUp.IsShown)
            {
                catchUp.IsShown = true;
                Report(s, catchUp);
            }
            Request(wanted, s, () =>
            {
                var (all, days) = _finished.GetValueOrDefault(s.PeerId!);
                days ??= [];
                foreach (var (asked, _) in catchUp.Asked) days[asked.Day] = asked.Digest;
                _finished[s.PeerId!] = (all, days);
                catchUp.Coming.Clear();
                AskForDays(catchUp, s);
            });
        }
        SendBacklog(s);
    }

    // ================================================================ what comes in

    /// <summary>A clip that was requested for a day. The app hears of many at a time, because it draws its list again for each report, and the other devices compare for
    /// themselves. False for any other clip.</summary>
    bool NoteCaughtUp(StoredClip sc, PeerSession s)
    {
        if (s.CatchUp is not { } catchUp || !catchUp.Coming.Remove(sc.Id)) return false;
        catchUp.Arrived.Add(sc);
        catchUp.Received++;
        if (DateTime.UtcNow - catchUp.Reported >= HistoryReport) Report(s, catchUp);
        return true;
    }

    /// <summary>Tells the app what has come since the last time. The tick calls it, too, when something large is on its way.</summary>
    void ReportHistory(PeerSession s)
    {
        if (s.CatchUp is { Arrived.Count: > 0 } catchUp && DateTime.UtcNow - catchUp.Reported >= HistoryReport) Report(s, catchUp);
    }

    void Report(PeerSession s, HistoryCatchUp catchUp)
    {
        catchUp.Reported = DateTime.UtcNow;
        // A full history can have dropped some of them already.
        var over = _store.Trim();
        if (over.Count > 0) Emit(new NodeEvent.ClipsDeleted(over));
        var arrived = catchUp.Arrived.Select(c => _store.Get(c.Id)).OfType<StoredClip>().ToList();
        catchUp.Arrived.Clear();
        if (arrived.Count > 0) Emit(new NodeEvent.HistoryAdded(arrived));
        if (catchUp.IsShown) Emit(new NodeEvent.HistoryProgress(s.PeerId!, catchUp.Received, catchUp.Total, Done: false));
    }

    /// <summary>The next device begins before this one is done for the app, so that there is no gap in what the user sees.</summary>
    void FinishCatchUp(HistoryCatchUp catchUp, PeerSession s)
    {
        s.CatchUp = null;
        Report(s, catchUp);
        CompareNext();
        if (catchUp.IsShown) Emit(new NodeEvent.HistoryProgress(s.PeerId!, catchUp.Received, catchUp.Received, Done: true));
    }

    /// <summary>The session is over. When not all of it has come, nobody knows any more which day that was from.</summary>
    void EndCatchUp(PeerSession s)
    {
        if (s.PeerId is { } pid && (s.Requested.Count > 0 || s.PendingBlobs.Count > 0)) _finished.Remove(pid);
        if (s.CatchUp is { } catchUp) FinishCatchUp(catchUp, s);
    }
}
