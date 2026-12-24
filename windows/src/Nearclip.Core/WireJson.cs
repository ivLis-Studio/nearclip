using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Nearclip.Core;

/// <summary>Builds wire JSON with a fixed field order (raw UTF-8, no HTML escaping) and reads it tolerantly:
/// unknown fields are ignored and <c>null</c> counts as omitted (PROTOCOL.md §0).</summary>
public static class WireJson
{
    static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
        SkipValidation = false,
    };

    public static byte[] Object(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return buffer.WrittenSpan.ToArray();
    }

    // ---- handshake (plaintext) ----

    public static byte[] HelloMember(string id, string groupTag, byte[] e, byte[] n) => Object(w =>
    {
        w.WriteString("t", "hello"); w.WriteNumber("v", 1); w.WriteString("mode", "member"); w.WriteString("id", id);
        w.WriteString("gt", groupTag); w.WriteString("e", B64u.Encode(e)); w.WriteString("n", B64u.Encode(n));
    });

    public static byte[] HelloPairQr(string id, byte[] e, byte[] n) => Object(w =>
    {
        w.WriteString("t", "hello"); w.WriteNumber("v", 1); w.WriteString("mode", "pair-qr"); w.WriteString("id", id);
        w.WriteString("e", B64u.Encode(e)); w.WriteString("n", B64u.Encode(n));
    });

    public static byte[] HelloPairCodeJoiner(string id, byte[] e, string name, string platform) => Object(w =>
    {
        w.WriteString("t", "hello"); w.WriteNumber("v", 1); w.WriteString("mode", "pair-code"); w.WriteString("id", id);
        w.WriteString("e", B64u.Encode(e)); w.WriteString("nm", name); w.WriteString("pf", platform);
    });

    public static byte[] HelloPairCodeInviter(string id, byte[] e, byte[] commit, string name, string platform) => Object(w =>
    {
        w.WriteString("t", "hello"); w.WriteNumber("v", 1); w.WriteString("mode", "pair-code"); w.WriteString("id", id);
        w.WriteString("e", B64u.Encode(e)); w.WriteString("c", B64u.Encode(commit)); w.WriteString("nm", name); w.WriteString("pf", platform);
    });

    public static byte[] PairNonce(byte[] n) => Object(w => { w.WriteString("t", "pair_nonce"); w.WriteString("n", B64u.Encode(n)); });

    public static byte[] Error(string code, string? msg = null) => Object(w =>
    {
        w.WriteString("t", "error"); w.WriteString("code", code);
        if (msg is not null) w.WriteString("msg", msg);
    });

    // ---- session messages ----

    public static byte[] Simple(string type) => Object(w => w.WriteString("t", type));

    public static byte[] Bye(string reason) => Object(w => { w.WriteString("t", "bye"); w.WriteString("reason", reason); });

    /// <param name="imageText">"Search text in images" is on: only then is <c>imgtext1</c> advertised (PROTOCOL.md §13.1).</param>
    public static byte[] Welcome(MemberRecord device, IEnumerable<MemberRecord> members, IEnumerable<Endpoint> addrs, bool extended = false,
        bool imageText = true) => Object(w =>
    {
        w.WriteString("t", "welcome");
        if (extended)
        {
            w.WriteStartArray("features");
            foreach (var feature in Features)
                if (imageText || feature != "imgtext1") w.WriteStringValue(feature);
            w.WriteEndArray();
        }
        w.WritePropertyName("device"); WriteMember(w, device);
        w.WritePropertyName("members"); WriteMembers(w, members);
        w.WriteStartArray("addrs");
        foreach (var a in addrs) { w.WriteStartObject(); w.WriteString("h", a.H); w.WriteNumber("p", a.P); w.WriteEndObject(); }
        w.WriteEndArray();
    });

    /// <summary><c>welcome.features</c> (PROTOCOL.md §11, §6.8, §6.2, §12.1, §13.1).</summary>
    public static readonly string[] Features =
        ["policy1", "rekey1", "file1", "filewindow1", "freshhistory1", "clipreceipt1", "clear1", "receipt2", "pin1", "fileclip1", "merge1",
            "open1", "status1", "imgtext1"];

    /// <param name="clear">The stored clear marker for a <c>clear1</c> peer: its id and its age (PROTOCOL.md §12.2).</param>
    public static byte[] Inventory(IEnumerable<InvEntry> clips, IEnumerable<IdTs> dels, (string Id, long AgeMs)? clear = null) => Object(w =>
    {
        w.WriteString("t", "inv");
        w.WriteStartArray("clips");
        foreach (var c in clips)
        {
            w.WriteStartObject();
            w.WriteString("id", c.Id);
            w.WriteNumber("ts", c.Ts);
            if (c.AgeMs is { } age) w.WriteNumber("ageMs", age);
            if (c.Pinned is { } pinned) w.WriteBoolean("pinned", pinned);
            if (c.PinTs is { } pinTs) w.WriteNumber("pinTs", pinTs);
            if (c.Read == true) w.WriteBoolean("txt", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WritePropertyName("dels"); WriteIdTs(w, dels);
        if (clear is { } marker)
        {
            w.WriteStartObject("clear");
            w.WriteString("id", marker.Id);
            w.WriteNumber("ageMs", marker.AgeMs);
            w.WriteEndObject();
        }
    });

    public static byte[] Want(IEnumerable<string> ids) => Object(w =>
    {
        w.WriteString("t", "want");
        w.WriteStartArray("ids");
        foreach (var id in ids) w.WriteStringValue(id);
        w.WriteEndArray();
    });

    /// <param name="pin">The stored pin state for a <c>pin1</c> peer (PROTOCOL.md §12.4).</param>
    public static byte[] ClipMessage(Clip c, bool live, long ageMs, (bool Pinned, long Ts)? pin = null) => Object(w =>
    {
        w.WriteString("t", "clip");
        w.WriteBoolean("live", live);
        w.WriteNumber("ageMs", ageMs);
        if (pin is { } p)
        {
            w.WriteStartObject("pin");
            w.WriteBoolean("pinned", p.Pinned);
            w.WriteNumber("ts", p.Ts);
            w.WriteEndObject();
        }
        w.WritePropertyName("clip"); WriteClip(w, c);
    });

    /// <summary>A live image is on its way (PROTOCOL.md §6.6).</summary>
    public static byte[] Incoming(string id) => Object(w =>
    {
        w.WriteString("t", "incoming");
        w.WriteString("id", id);
        w.WriteString("kind", "image");
    });

    /// <summary>The announced image will not be sent after all.</summary>
    public static byte[] IncomingCancel(string id) => Object(w =>
    {
        w.WriteString("t", "incoming");
        w.WriteString("id", id);
        w.WriteBoolean("cancel", true);
    });

    public static byte[] Delete(IEnumerable<IdTs> items) => Object(w =>
    {
        w.WriteString("t", "del");
        w.WritePropertyName("items"); WriteIdTs(w, items);
    });

    /// <summary>Clear history everywhere (PROTOCOL.md §12.2).</summary>
    public static byte[] Clear(string id, long ageMs) => Object(w =>
    {
        w.WriteString("t", "clear");
        w.WriteString("id", id);
        w.WriteNumber("ageMs", ageMs);
    });

    /// <summary>Pin changes (PROTOCOL.md §12.4).</summary>
    public static byte[] Pin(IEnumerable<(string Id, bool Pinned, long Ts)> items) => Object(w =>
    {
        w.WriteString("t", "pin");
        w.WriteStartArray("items");
        foreach (var (id, pinned, ts) in items)
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteBoolean("pinned", pinned);
            w.WriteNumber("ts", ts);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    public static byte[] Members(IEnumerable<MemberRecord> members) => Object(w =>
    {
        w.WriteString("t", "members");
        w.WritePropertyName("members"); WriteMembers(w, members);
    });

    /// <summary>Asks a device to open a link (PROTOCOL.md §13.2).</summary>
    public static byte[] Open(string id, string url, long ageMs) => Object(w =>
    {
        w.WriteString("t", "open");
        w.WriteString("id", id);
        w.WriteString("url", url);
        w.WriteNumber("ageMs", ageMs);
    });

    public static byte[] OpenAnswer(string id, OpenResult result) => Object(w =>
    {
        w.WriteString("t", "open_result");
        w.WriteString("id", id);
        w.WriteString("result", OpenResultName(result));
    });

    public static string OpenResultName(OpenResult result) => result switch
    {
        OpenResult.Opened => "opened",
        OpenResult.Tap => "tap",
        OpenResult.Refused => "refused",
        _ => "failed",
    };

    /// <summary>Any other value counts as a failure (PROTOCOL.md §13.2).</summary>
    public static OpenResult ReadOpenResult(string? name) => name switch
    {
        "opened" => OpenResult.Opened,
        "tap" => OpenResult.Tap,
        "refused" => OpenResult.Refused,
        _ => OpenResult.Failed,
    };

    /// <summary>This device's battery (PROTOCOL.md §13.3).</summary>
    public static byte[] Status(BatteryStatus battery) => Object(w =>
    {
        w.WriteString("t", "status");
        w.WriteNumber("battery", battery.Level);
        w.WriteBoolean("charging", battery.Charging);
    });

    /// <summary>Text recognized in images (PROTOCOL.md §13.4).</summary>
    public static byte[] ImageText(IEnumerable<(string Id, string Text)> items) => Object(w =>
    {
        w.WriteString("t", "imgtext");
        w.WriteStartArray("items");
        foreach (var (id, text) in items)
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteString("text", text);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    /// <param name="group">With <paramref name="roster"/>, lets the other side see what the sender would lose by joining
    /// (PROTOCOL.md §5.3).</param>
    public static byte[] PairRequest(MemberRecord device, bool offer = false, List<MemberRecord>? roster = null, string? group = null) => Object(w =>
    {
        w.WriteString("t", offer ? "pair_offer" : "pair_request");
        if (group != null) w.WriteString("group", group);
        if (roster != null) { w.WritePropertyName("roster"); WriteMembers(w, roster); }
        w.WritePropertyName("device"); WriteMember(w, device);
    });

    public static byte[] PairAccept(string groupId, byte[] groupKey, MemberRecord device, IEnumerable<MemberRecord> members) => Object(w =>
    {
        w.WriteString("t", "pair_accept");
        w.WriteStartObject("group"); w.WriteString("id", groupId); w.WriteString("key", B64u.Encode(groupKey)); w.WriteEndObject();
        w.WritePropertyName("device"); WriteMember(w, device);
        w.WritePropertyName("members"); WriteMembers(w, members);
    });

    public static void WriteMember(Utf8JsonWriter w, MemberRecord m)
    {
        w.WriteStartObject();
        w.WriteString("id", m.Id);
        w.WriteString("name", m.Name);
        w.WriteString("platform", m.Platform);
        if (m.Model is not null) w.WriteString("model", m.Model);
        if (m.App is not null) w.WriteString("app", m.App);
        w.WriteNumber("addedAt", m.AddedAt);
        w.WriteNumber("updatedAt", m.UpdatedAt);
        w.WriteBoolean("removed", m.Removed);
        if (m.HistoryToken is not null) w.WriteString("historyToken", m.HistoryToken);
        w.WriteEndObject();
    }

    /// <param name="refused">Why the recipient did not store the clip (PROTOCOL.md §12.3), or null for a receipt.</param>
    public static byte[] ClipReceipt(string id, string? refused = null) => Object(w =>
    {
        w.WriteString("t", "clip_receipt");
        w.WriteString("id", id);
        if (refused is not null) w.WriteString("refused", refused);
    });

    public static void WriteMembers(Utf8JsonWriter w, IEnumerable<MemberRecord> members)
    {
        w.WriteStartArray();
        foreach (var m in members) WriteMember(w, m);
        w.WriteEndArray();
    }

    public static void WriteClip(Utf8JsonWriter w, Clip c)
    {
        w.WriteStartObject();
        w.WriteString("id", c.Id);
        w.WriteNumber("ts", c.Ts);
        w.WriteString("src", c.Src);
        w.WriteString("kind", c.Kind);
        if (c.Text is not null) w.WriteString("text", c.Text);
        if (c.Mime is not null) w.WriteString("mime", c.Mime);
        if (c.Size is { } size) w.WriteNumber("size", size);
        if (c.Sha is not null) w.WriteString("sha", c.Sha);
        if (c.W is { } width) w.WriteNumber("w", width);
        if (c.H is { } height) w.WriteNumber("h", height);
        if (c.IsCode) w.WriteBoolean("otp", true);
        if (c.Receipt == true) w.WriteBoolean("receipt", true);
        if (c.IsText && !c.IsCode)
        {
            if (c.Html is not null) w.WriteString("html", c.Html);
            if (c.Rtf is not null) w.WriteString("rtf", c.Rtf);
        }
        if (c.IsSensitive) w.WriteString("sensitive", c.Sensitive);
        if (c.IsSnippet) w.WriteBoolean("snippet", true);
        if (c.HistoryFor is { } historyFor)
        {
            w.WriteStartArray("historyFor");
            foreach (var token in historyFor) w.WriteStringValue(token);
            w.WriteEndArray();
        }
        if (c.Recipients is { } to) { w.WriteStartArray("recipients"); foreach (var id in to) w.WriteStringValue(id); w.WriteEndArray(); }
        w.WriteEndObject();
    }

    static void WriteIdTs(Utf8JsonWriter w, IEnumerable<IdTs> items)
    {
        w.WriteStartArray();
        foreach (var it in items) { w.WriteStartObject(); w.WriteString("id", it.Id); w.WriteNumber("ts", it.Ts); w.WriteEndObject(); }
        w.WriteEndArray();
    }

    // ---- tolerant readers ----

    public static JsonElement? Prop(JsonElement o, string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    public static string? Str(JsonElement o, string key) => Prop(o, key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static long? Long(JsonElement o, string key)
    {
        if (Prop(o, key) is not { ValueKind: JsonValueKind.Number } v) return null;
        if (v.TryGetInt64(out var l)) return l;
        if (v.TryGetDouble(out var d) && double.IsFinite(d) && Math.Abs(d) < 9.2e18) return (long)d;
        return null;
    }

    public static bool? Bool(JsonElement o, string key) => Prop(o, key) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        _ => null,
    };

    public static IEnumerable<JsonElement> Arr(JsonElement o, string key) =>
        Prop(o, key) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    public static MemberRecord? ReadMember(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var id = Ids.Norm(Str(e, "id"));
        if (id.Length == 0) return null;
        return new MemberRecord(id, Str(e, "name") ?? "", Str(e, "platform") ?? "", Str(e, "model"), Str(e, "app"),
            Long(e, "addedAt") ?? 0, Long(e, "updatedAt") ?? 0, Bool(e, "removed") ?? false, ReadHistoryToken(Str(e, "historyToken")));
    }

    static string? ReadHistoryToken(string? value) => Guid.TryParseExact(value, "D", out var token) ? token.ToString("D") : null;

    public static List<MemberRecord> ReadMembers(JsonElement o, string key) =>
        Arr(o, key).Select(ReadMember).Where(m => m is not null).Select(m => m!).ToList();

    /// <summary>Whether <c>welcome.features</c> lists <paramref name="feature"/>.</summary>
    public static bool HasFeature(JsonElement o, string feature) =>
        Arr(o, "features").Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == feature);

    /// <summary><c>html</c> within the limit (PROTOCOL.md §12.5), else null.</summary>
    public static string? ValidHtml(string? html) =>
        string.IsNullOrEmpty(html) || System.Text.Encoding.UTF8.GetByteCount(html) > Wire.MaxFormat ? null : html;

    /// <summary><c>rtf</c> as canonical b64u when it decodes to 1 … 2 MiB (PROTOCOL.md §12.5), else null.</summary>
    public static string? ValidRtf(string? rtf) =>
        B64u.Decode(rtf) is { Length: > 0 and <= Wire.MaxFormat } bytes ? B64u.Encode(bytes) : null;

    public static Clip? ReadClip(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var id = Ids.Norm(Str(e, "id"));
        var kind = Str(e, "kind");
        var src = Ids.Norm(Str(e, "src"));
        if (!Guid.TryParseExact(id, "D", out _) || !Guid.TryParseExact(src, "D", out _) || kind is null) return null;
        string[]? recipients = null;
        if (Prop(e, "recipients") is { } to) {
            if (to.ValueKind != JsonValueKind.Array || to.GetArrayLength() > 256) return null;
            var list = new List<string>();
            foreach (var item in to.EnumerateArray()) {
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParseExact(item.GetString(), "D", out _)) return null;
                list.Add(Ids.Norm(item.GetString()));
            }
            recipients = list.ToArray();
        }
        var text = kind == "text";
        var code = text && Bool(e, "otp") == true;
        var sensitive = text ? Str(e, "sensitive") : null;
        if (sensitive is { Length: 0 or > 64 }) sensitive = null;
        return new Clip(id, Long(e, "ts") ?? 0, Ids.Norm(Str(e, "src")), kind, Str(e, "text"), Str(e, "mime"), Long(e, "size"),
            Str(e, "sha")?.ToLowerInvariant(), (int?)Long(e, "w"), (int?)Long(e, "h"),
            code ? true : null,
            recipients,
            Prop(e, "historyFor") is null ? null : Arr(e, "historyFor").Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => ReadHistoryToken(x.GetString())).OfType<string>().ToArray(),
            Bool(e, "receipt"),
            // Malformed or oversized formats are dropped, the clip is kept; codes never carry formats (§12.5).
            text && !code ? ValidHtml(Str(e, "html")) : null,
            text && !code ? ValidRtf(Str(e, "rtf")) : null,
            sensitive,
            text && Bool(e, "snippet") == true ? true : null);
    }

    public static List<IdTs> ReadIdTs(JsonElement o, string key) =>
        Arr(o, key).Where(x => x.ValueKind == JsonValueKind.Object && Str(x, "id") is { Length: > 0 })
            .Select(x => new IdTs(Ids.Norm(Str(x, "id")), Long(x, "ts") ?? 0)).ToList();

    public static List<Endpoint> ReadEndpoints(JsonElement o, string key) =>
        Arr(o, key).Select(x => new Endpoint(Str(x, "h") ?? "", (int)(Long(x, "p") ?? 0)))
            .Where(a => a.H.Length > 0 && a.P is > 0 and < 65536).ToList();
}
