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
    /// <param name="app">Its Nearclip version. 1.6.0 and 1.7.0 also leave out the features that came later.</param>
    public ScriptedMember(TestPeer node, bool features, string? id = null, string app = "test")
    {
        Id = id ?? Ids.New();
        var key = node.Node.GroupKey;
        _tcp = new TcpClient("127.0.0.1", node.Port) { NoDelay = true };
        _stream = _tcp.GetStream();
        using var eph = new EphemeralKey();
        var hello = WireJson.HelloMember(Id, NcCrypto.GroupTag(key), eph.PublicX963, NcCrypto.Random(16));
        _stream.Write(Framing.Encode(hello));
        var reply = Read(10) ?? throw new XunitException("no hello from " + node.Name);
        using var doc = JsonDocument.Parse(reply);
        if (WireJson.Str(doc.RootElement, "t") != "hello") throw new XunitException("expected hello: " + Encoding.UTF8.GetString(reply));
        var z = eph.SharedSecret(B64u.Decode(WireJson.Str(doc.RootElement, "e")) ?? []);
        var okm = NcCrypto.Hkdf(z, NcCrypto.AuthKey(key), [.. Encoding.UTF8.GetBytes("nearclip-session"), .. NcCrypto.Sha256(hello, reply)], 64);
        _send = new FrameCipher(okm[..32]);
        _recv = new FrameCipher(okm[32..]);
        var now = Clock.NowMs();
        var me = new MemberRecord(Id, features ? "Current device" : "Older device", "cli", null, app, now, now, false);
        var welcome = Encoding.UTF8.GetString(WireJson.Welcome(me, [], [], extended: features));
        var later = app switch { "1.6.0" => 5, "1.7.0" => 2, _ => 0 };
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

    /// <summary>The messages up to and including the next one of this type.</summary>
    List<JsonElement> ReadUntil(string type, double seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        var messages = new List<JsonElement>();
        while (true)
        {
            var left = end - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) throw new XunitException("timed out waiting for " + type);
            byte[] frame;
            try { frame = Read(left.TotalSeconds) ?? throw new XunitException("the node closed the session before " + type); }
            catch (OperationCanceledException) { throw new XunitException("timed out waiting for " + type); }
            var plain = _recv.Open(frame);
            if (plain.Length == 0 || plain[0] != Wire.TypeJson) continue;
            using var doc = JsonDocument.Parse(plain.AsMemory(1));
            messages.Add(doc.RootElement.Clone());
            if (WireJson.Str(doc.RootElement, "t") == type) return messages;
        }
    }

    public void Dispose()
    {
        _tcp.Dispose();
        _send.Dispose();
        _recv.Dispose();
    }
}
