using System.Text;
using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>Opening a link on another device (PROTOCOL.md §13.2).</summary>
public sealed partial class NearclipNode
{
    static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(5);
    const int OpensPerMinute = 10;
    const int RememberedOpens = 1000;
    bool _opensLinks = true;
    /// <summary>Requests of the last 10 minutes and their answers, null while the app has not answered.</summary>
    readonly Dictionary<(string Peer, string Id), (long At, OpenResult? Result)> _opens = new();
    /// <summary>When each device last asked, at most <see cref="OpensPerMinute"/> times.</summary>
    readonly Dictionary<string, List<long>> _openTimes = new();
    /// <summary>Requests of this device that wait for an answer.</summary>
    readonly Dictionary<string, (string Peer, TaskCompletionSource<OpenResult> Done)> _asked = new();

    /// <summary>"Open links from my devices" (default on).</summary>
    public void SetOpensLinks(bool on) => Q.Post(() => _opensLinks = on);

    /// <summary>Whether the device is connected and takes links to open.</summary>
    public bool SupportsOpen(string peer) => Q.Invoke(() => _online.GetValueOrDefault(Ids.Norm(peer)) is { SupportsOpen: true });

    /// <summary>Asks a connected device to open an <c>http</c>, <c>https</c> or <c>tel:</c> link. Failed when it cannot be asked
    /// or does not answer within 5 seconds.</summary>
    public Task<OpenResult> OpenLinkAsync(string url, string peer)
    {
        var done = new TaskCompletionSource<OpenResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Q.Post(() =>
        {
            var to = Ids.Norm(peer);
            if (!IsOpenable(url) || _online.GetValueOrDefault(to) is not { IsMember: true, SupportsOpen: true } s || !PolicyFor(to).Send)
            {
                done.SetResult(OpenResult.Failed);
                return;
            }
            var id = Ids.New();
            _asked[id] = (to, done);
            s.SendJson(Open(id, url, 0));
            Q.After(OpenTimeout, () => FinishOpen(id, OpenResult.Failed));
        });
        return done.Task;
    }

    /// <summary>The app's answer to <see cref="NodeEvent.OpenRequest"/>.</summary>
    public void AnswerOpen(string id, OpenResult result) => Q.Post(() =>
    {
        foreach (var key in _opens.Where(kv => kv.Key.Id == id && kv.Value.Result is null).Select(kv => kv.Key).ToList())
        {
            _opens[key] = (_opens[key].At, result);
            _online.GetValueOrDefault(key.Peer)?.SendJson(OpenAnswer(id, result));
        }
    });

    /// <summary>An absolute web address with a host, or <c>tel:</c> with a number.</summary>
    internal static bool IsOpenable(string url)
    {
        if (Encoding.UTF8.GetByteCount(url) > Wire.MaxOpenUrl || url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return false;
        if (IsCall(url)) return url.Length is >= 7 and <= 24 && url.AsSpan(4).IndexOfAnyExcept("0123456789+*#") < 0;
        return (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) &&
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Host.Length > 0;
    }

    static bool IsCall(string url) => url.StartsWith("tel:", StringComparison.Ordinal);

    void HandleOpen(JsonElement o, PeerSession s)
    {
        if (!s.SupportsOpen || !IsRegistered(s) || !Guid.TryParseExact(Str(o, "id"), "D", out var guid)) return;
        var now = Now();
        var key = (Peer: s.PeerId!, Id: guid.ToString("D"));
        foreach (var old in _opens.Where(kv => now - kv.Value.At >= 600_000).Select(kv => kv.Key).ToList()) _opens.Remove(old);
        if (_opens.TryGetValue(key, out var seen))
        {
            if (seen.Result is { } again) s.SendJson(OpenAnswer(key.Id, again));
            return;
        }
        var url = Str(o, "url") ?? "";
        var often = AsksTooOften(key.Peer, now);
        if (often || !_opensLinks || !PolicyFor(key.Peer).Receive || !IsOpenable(url) || (IsCall(url) && Platform is not ("android" or "ios")) ||
            Math.Clamp(Long(o, "ageMs") ?? 0, 0, Wire.MaxAgeMs) > 60_000)
        {
            // Requests that were passed on are few; only refused ones can pile up.
            if (_opens.Count >= RememberedOpens)
                foreach (var oldest in _opens.Where(kv => kv.Value.Result == OpenResult.Refused).OrderBy(kv => kv.Value.At).Take(1).Select(kv => kv.Key).ToList())
                    _opens.Remove(oldest);
            _opens[key] = (now, OpenResult.Refused);
            s.SendJson(OpenAnswer(key.Id, OpenResult.Refused));
            return;
        }
        _opens[key] = (now, null);
        Emit(new NodeEvent.OpenRequest(key.Id, url, key.Peer));
    }

    bool AsksTooOften(string peer, long now)
    {
        if (!_openTimes.TryGetValue(peer, out var times)) _openTimes[peer] = times = [];
        times.RemoveAll(t => now - t is < 0 or >= 60_000);
        var often = times.Count >= OpensPerMinute;
        if (often) times.RemoveAt(0);
        times.Add(now);
        return often;
    }

    void HandleOpenResult(JsonElement o, PeerSession s)
    {
        var id = Ids.Norm(Str(o, "id"));
        if (IsRegistered(s) && _asked.TryGetValue(id, out var ask) && ask.Peer == s.PeerId) FinishOpen(id, ReadOpenResult(Str(o, "result")));
    }

    void FinishOpen(string id, OpenResult result)
    {
        if (_asked.Remove(id, out var ask)) ask.Done.SetResult(result);
    }
}
