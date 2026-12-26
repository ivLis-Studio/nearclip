using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit.Sdk;

namespace Nearclip.Core.Tests;

/// <summary>A member session the test drives by hand (PROTOCOL.md §4): it has the group key, so the node takes it as a
/// member. Its welcome advertises no features at all (an older device: no clear1, no pin1) or every feature of this
/// build, or those of 1.6 or 1.7. It reads what the node sends and sends what the test gives it.</summary>
internal sealed class ScriptedMember : IDisposable
{
    readonly TcpClient _tcp;
    readonly NetworkStream _stream;
    readonly FrameCipher _send;
    readonly FrameCipher _recv;

    public string Id { get; }

    /// <param name="id">The device it is, to come back as the same one.</param>
    /// <param name="app">Its Nearclip version. 1.6.0 to 1.8.0 also leave out the features that came later.</param>
    /// <param name="key">The key of the group that it uses. By default the one the node has now.</param>
    /// <param name="identity">Who it shows that it is (PROTOCOL.md §16.2).</param>
    /// <param name="newer">The tag of a newer key that it says it has.</param>
    /// <param name="added">When it was added to the group, as it says.</param>
    /// <param name="device">Changes what it says about itself.</param>
    /// <param name="port">Where it connects when that is not the listener of the node: the port for what comes over Bluetooth (PROTOCOL.md §16.10).</param>
    public ScriptedMember(TestPeer node, bool features, string? id = null, string app = "test", byte[]? key = null, KeyPair? identity = null, string? newer = null, long? added = null,
        Func<MemberRecord, MemberRecord>? device = null, int? port = null)
    {
        Id = id ?? Ids.New();
        key ??= node.Node.GroupKey;
        _tcp = new TcpClient("127.0.0.1", port ?? node.Port) { NoDelay = true };
        _stream = _tcp.GetStream();
        using var eph = new KeyPair();
        var hello = WireJson.HelloMember(Id, NcCrypto.GroupTag(key), eph.PublicX963, NcCrypto.Random(16));
        _stream.Write(Framing.Encode(hello));
        var reply = Read(10) ?? throw new XunitException("no hello from " + node.Name);
        using var doc = JsonDocument.Parse(reply);
        if (WireJson.Str(doc.RootElement, "t") != "hello") throw new XunitException("expected hello: " + Encoding.UTF8.GetString(reply));
        var (peer, transcript) = (B64u.Decode(WireJson.Str(doc.RootElement, "e")) ?? [], NcCrypto.Sha256(hello, reply));
        var okm = NcCrypto.Hkdf(eph.SharedSecret(peer), NcCrypto.AuthKey(key), [.. Encoding.UTF8.GetBytes("nearclip-session"), .. transcript], 64);
        _send = new FrameCipher(okm[..32]);
        _recv = new FrameCipher(okm[32..]);
        var now = Clock.NowMs();
        var me = new MemberRecord(Id, features ? "Current device" : "Older device", "cli", null, app, added ?? now, now, false, Key: identity is null ? null : B64u.Encode(identity.PublicX963));
        if (device is not null) me = device(me);
        var welcome = Encoding.UTF8.GetString(WireJson.Welcome(me, [], [], extended: features, proof: identity?.Proof(peer, transcript), groupTag: newer));
        var later = app switch { "1.6.0" => 8, "1.7.0" => 5, "1.8.0" => 3, _ => 0 };
        foreach (var feature in WireJson.Features.TakeLast(later)) welcome = welcome.Replace($",\"{feature}\"", "");
        Send(welcome);
    }

    byte[]? Read(double seconds)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        return Framing.ReadAsync(_stream, cts.Token).GetAwaiter().GetResult();
    }

    public void Send(byte[] json) => SendFrame([Wire.TypeJson, .. json]);

    public void Send(string json) => Send(Encoding.UTF8.GetBytes(json));

    /// <summary>A whole blob of at most one chunk.</summary>
    public void SendBlob(string clip, byte[] blob) => SendChunk(clip, 0, blob);

    public void SendChunk(string clip, byte index, byte[] data) => SendFrame([Wire.TypeChunk, .. Encoding.ASCII.GetBytes(clip), 0, 0, 0, index, .. data]);

    void SendFrame(byte[] plain) => _stream.Write(Framing.Encode(_send.Seal(plain)));

    /// <summary>The next message of this type from the node; other messages are skipped.</summary>
    public JsonElement Next(string type, double seconds = 15) => ReadUntil(type, seconds)[^1];

    /// <summary>Returns once the node has handled everything sent before (it answers a ping in order), with the messages it
    /// sent until then.</summary>
    public List<JsonElement> Sync()
    {
        Send(WireJson.Simple("ping"));
        return ReadUntil("pong", 15);
    }

    /// <summary>Everything until the node closes the session.</summary>
    public List<JsonElement> Rest() => ReadUntil(null, 20);

    /// <summary>The messages up to and including the next one of this type. Null: all of them.</summary>
    List<JsonElement> ReadUntil(string? type, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        var messages = new List<JsonElement>();
        while (true)
        {
            var left = end - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new XunitException("timed out waiting for " + type);
            byte[]? frame;
            try { frame = Read(left.TotalSeconds); }
            catch (OperationCanceledException) { throw new XunitException("timed out waiting for " + type); }
            catch (IOException) { frame = null; }
            if (frame is null) return type is null ? messages : throw new XunitException("the node closed the session before " + type);
            var plain = _recv.Open(frame);
            if (plain.Length == 0 || plain[0] != Wire.TypeJson) continue;
            using var doc = JsonDocument.Parse(plain.AsMemory(1));
            messages.Add(doc.RootElement.Clone());
            if (type is not null && WireJson.Str(doc.RootElement, "t") == type) return messages;
        }
    }

    public void Dispose()
    {
        _tcp.Dispose();
        _send.Dispose();
        _recv.Dispose();
    }
}
