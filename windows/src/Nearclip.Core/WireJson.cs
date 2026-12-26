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
    /// <param name="proof">Shows who this device is (§16.2).</param>
    /// <param name="groupTag">On a session that uses an old key: the tag of the current one (§16.2).</param>
    /// <param name="moved">And that is the key of another group.</param>
    public static byte[] Welcome(MemberRecord device, IEnumerable<MemberRecord> members, IEnumerable<Endpoint> addrs, bool extended = false,
        bool imageText = true, string? proof = null, string? groupTag = null, bool moved = false) => Object(w =>
    {
        w.WriteString("t", "welcome");
        if (proof is not null) w.WriteString("proof", proof);
        if (groupTag is not null) w.WriteString("gt", groupTag);
        if (moved) w.WriteBoolean("moved", true);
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

    /// <summary><c>welcome.features</c> (PROTOCOL.md §11, §6.8, §6.2, §12.1, §13.1, §14.1, §15.1, §16.1).</summary>
    public static readonly string[] Features =
        ["policy1", "rekey1", "file1", "filewindow1", "freshhistory1", "clipreceipt1", "clear1", "receipt2", "pin1", "fileclip1", "merge1",
            "open1", "status1", "imgtext1", "folder1", "title1", "rules1", "keyword1", "linkpic1", "identity1", "days1", "autofolder1"];

    /// <param name="clear">The stored clear marker for a <c>clear1</c> peer: its id and its age (PROTOCOL.md §12.2).</param>
    /// <param name="all">What the peer could get in all, as one value, for a <c>days1</c> peer (§16.3).</param>
    public static byte[] Inventory(IEnumerable<InvEntry> clips, IEnumerable<IdTs> dels, (string Id, long AgeMs)? clear = null, string? all = null) => Object(w =>
    {
        w.WriteString("t", "inv");
        WriteEntries(w, clips);
        w.WritePropertyName("dels"); WriteIdTs(w, dels);
        if (clear is { } marker)
        {
            w.WriteStartObject("clear");
            w.WriteString("id", marker.Id);
            w.WriteNumber("ageMs", marker.AgeMs);
            w.WriteEndObject();
        }
        if (all is not null) w.WriteString("all", all);
    });

    static void WriteEntries(Utf8JsonWriter w, IEnumerable<InvEntry> clips)
    {
        w.WriteStartArray("clips");
        foreach (var c in clips)
        {
            w.WriteStartObject();
            w.WriteString("id", c.Id);
            w.WriteNumber("ts", c.Ts);
            if (c.Image == true) w.WriteString("k", "image");
            if (c.AgeMs is { } age) w.WriteNumber("ageMs", age);
            if (c.Pinned is { } pinned) w.WriteBoolean("pinned", pinned);
            if (c.PinTs is { } pinTs) w.WriteNumber("pinTs", pinTs);
            if (c.Read is { } read) w.WriteBoolean("txt", read);
            if (c.Folder is { } folder) w.WriteString("folder", folder);
            if (c.FolderTs is { } folderTs) w.WriteNumber("folderTs", folderTs);
            if (c.Titled == true) w.WriteBoolean("ttl", true);
            if (c.Words is { } words) WriteWords(w, words);
            if (c.WordsTs is { } wordsTs) w.WriteNumber("wordsTs", wordsTs);
            if (c.Pictured == true) w.WriteBoolean("pic", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <param name="mark">The peer answers with it when the last of them is out (PROTOCOL.md §16.3).</param>
    public static byte[] Want(IEnumerable<string> ids, long? mark = null) => Object(w =>
    {
        w.WriteString("t", "want");
        WriteTexts(w, "ids", ids);
        if (mark is { } m) w.WriteNumber("mark", m);
    });

    public static byte[] Wanted(long mark) => Object(w =>
    {
        w.WriteString("t", "wanted");
        w.WriteNumber("mark", mark);
    });

    /// <summary>Asks for the days of a history, or with a list for what is in these (PROTOCOL.md §16.3).</summary>
    public static byte[] WantDays(IEnumerable<long>? list = null) => Object(w =>
    {
        w.WriteString("t", "want_days");
        if (list is null) return;
        w.WriteStartArray("list");
        foreach (var day in list) w.WriteNumberValue(day);
        w.WriteEndArray();
    });

    public static byte[] Days(IEnumerable<DayDigest> days) => Object(w =>
    {
        w.WriteString("t", "days");
        WriteDays(w, days);
    });

    public static void WriteDays(Utf8JsonWriter w, IEnumerable<DayDigest> days)
    {
        w.WriteStartArray("items");
        foreach (var day in days)
        {
            w.WriteStartObject();
            w.WriteNumber("d", day.Day);
            w.WriteNumber("n", day.Count);
            w.WriteString("x", day.Digest);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    /// <param name="last">Nothing more comes of this day.</param>
    public static byte[] Day(long day, IEnumerable<InvEntry> clips, bool last) => Object(w =>
    {
        w.WriteString("t", "day");
        w.WriteNumber("d", day);
        WriteEntries(w, clips);
        if (last) w.WriteBoolean("last", true);
    });

    /// <param name="state">What the peer knows of the stored one (<see cref="ClipState.For"/>).</param>
    internal static byte[] ClipMessage(Clip c, bool live, long ageMs, ClipState? state = null) => Object(w =>
    {
        w.WriteString("t", "clip");
        w.WriteBoolean("live", live);
        w.WriteNumber("ageMs", ageMs);
        if (state is not null) WriteState(w, state);
        w.WritePropertyName("clip"); WriteClip(w, c);
    });

    /// <summary>What stands next to a clip in a message and in a backup.</summary>
    internal static void WriteState(Utf8JsonWriter w, ClipState state)
    {
        if (state.Pin is { } p)
        {
            w.WriteStartObject("pin");
            w.WriteBoolean("pinned", p.Pinned);
            w.WriteNumber("ts", p.Ts);
            w.WriteEndObject();
        }
        if (state.Folder is { } f)
        {
            w.WriteStartObject("folder");
            w.WriteString("name", f.Name);
            w.WriteNumber("ts", f.Ts);
            w.WriteEndObject();
        }
        if (state.Keywords is { } k)
        {
            w.WriteStartObject("keywords");
            WriteWords(w, k.Words);
            w.WriteNumber("ts", k.Ts);
            w.WriteEndObject();
        }
    }

    static void WriteWords(Utf8JsonWriter w, string[] words) => WriteTexts(w, "words", words);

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

    /// <summary>Another key for the group (<c>rekey</c>, PROTOCOL.md §11) or another group (<c>group_merge</c>, §5.3), with its members.</summary>
    /// <param name="previous">The tag of the key that the receiver has until then.</param>
    public static byte[] NewKey(string type, string previous, string groupId, byte[] key, IEnumerable<MemberRecord> members) => Object(w =>
    {
        w.WriteString("t", type);
        w.WriteString("previous", previous);
        w.WriteString("groupId", groupId);
        w.WriteString("key", B64u.Encode(key));
        w.WritePropertyName("members"); WriteMembers(w, members);
    });

    /// <summary>Folder changes (PROTOCOL.md §14.3).</summary>
    public static byte[] Folder(IEnumerable<(string Id, string Name, long Ts)> items) => Object(w =>
    {
        w.WriteString("t", "folder");
        w.WriteStartArray("items");
        foreach (var (id, name, ts) in items)
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteString("name", name);
            w.WriteNumber("ts", ts);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    /// <summary>Titles of links (PROTOCOL.md §14.4).</summary>
    public static byte[] Title(IEnumerable<(string Id, string Title)> items) => Object(w =>
    {
        w.WriteString("t", "title");
        w.WriteStartArray("items");
        foreach (var (id, title) in items)
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteString("title", title);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    /// <summary>Changes of keywords (PROTOCOL.md §15.2).</summary>
    public static byte[] Keywords(IEnumerable<(string Id, string[] Words, long Ts)> items) => Object(w =>
    {
        w.WriteString("t", "keywords");
        w.WriteStartArray("items");
        foreach (var (id, words, ts) in items)
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            WriteWords(w, words);
            w.WriteNumber("ts", ts);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });

    /// <summary>The picture of a link (PROTOCOL.md §15.3).</summary>
    public static byte[] LinkPicture(string id, byte[] jpeg) => Object(w =>
    {
        w.WriteString("t", "linkpic");
        w.WriteString("id", id);
        w.WriteString("data", B64u.Encode(jpeg));
    });

    /// <summary>What devices of the group get (PROTOCOL.md §14.5).</summary>
    public static byte[] Rules(IEnumerable<RuleItem> rules) => Object(w =>
    {
        w.WriteString("t", "rules");
        WriteRules(w, rules);
    });

    public static void WriteRules(Utf8JsonWriter w, IEnumerable<RuleItem> rules)
    {
        w.WriteStartArray("items");
        foreach (var item in rules)
        {
            w.WriteStartObject();
            w.WriteString("device", item.Device);
            w.WriteNumber("ts", item.Ts);
            WriteRule(w, item.Rule);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    public static void WriteRule(Utf8JsonWriter w, DeviceRule rule)
    {
        if (rule.Kinds is { } kinds)
        {
            w.WriteStartArray("kinds");
            foreach (var kind in kinds) w.WriteStringValue(GroupRules.KindName(kind));
            w.WriteEndArray();
        }
        if (rule.When is { } when)
        {
            w.WriteStartObject("when");
            w.WriteStartArray("days");
            foreach (var day in when.Days) w.WriteNumberValue(day);
            w.WriteEndArray();
            w.WriteNumber("from", when.From);
            w.WriteNumber("to", when.To);
            w.WriteEndObject();
        }
    }

    /// <summary>Rules of folders that fill themselves (PROTOCOL.md §16.4).</summary>
    public static byte[] FolderRules(IEnumerable<FolderRule> rules) => Object(w =>
    {
        w.WriteString("t", "autofolders");
        w.WriteStartArray("items");
        foreach (var rule in rules) WriteFolderRule(w, rule);
        w.WriteEndArray();
    });

    public static void WriteFolderRule(Utf8JsonWriter w, FolderRule rule)
    {
        w.WriteStartObject();
        w.WriteString("id", rule.Id);
        if (rule.Ts > 0) w.WriteNumber("ts", rule.Ts);
        if (!rule.IsDeleted)
        {
            w.WriteNumber("at", rule.At);
            w.WriteString("folder", rule.Folder);
            WriteTexts(w, "kinds", rule.Kinds?.Select(ItemKinds.Name));
            WriteTexts(w, "words", rule.Words);
            WriteTexts(w, "apps", rule.Apps);
            WriteTexts(w, "src", rule.Sources);
        }
        w.WriteEndObject();
    }

    static void WriteTexts(Utf8JsonWriter w, string key, IEnumerable<string>? texts)
    {
        if (texts is null) return;
        w.WriteStartArray(key);
        foreach (var text in texts) w.WriteStringValue(text);
        w.WriteEndArray();
    }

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
        if (m.Key is not null) w.WriteString("key", m.Key);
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
        if (c.App is not null) w.WriteString("app", c.App);
        if (c.Replaces is not null) w.WriteString("replaces", c.Replaces);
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
        foreach (var it in items)
        {
            w.WriteStartObject();
            w.WriteString("id", it.Id);
            w.WriteNumber("ts", it.Ts);
            if (it.Back) w.WriteBoolean("back", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    // ---- tolerant readers ----

    public static JsonElement? Prop(JsonElement o, string key)
    {
        if (o.ValueKind != JsonValueKind.Object) return null;
        try { return o.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null ? v : null; }
        catch (InvalidOperationException) { return null; } // another name in it has half of a surrogate pair
    }

    public static string? Str(JsonElement o, string key) => Prop(o, key) is { } v ? Text(v) : null;

    /// <summary>The text of a string. Null for anything else, and for bytes that are no UTF-8 or half of a surrogate pair, which .NET only
    /// notices here.</summary>
    internal static string? Text(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.String) return null;
        try { return v.GetString(); }
        catch (InvalidOperationException) { return null; }
    }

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

    /// <summary>The time of a change, or null when it is none that counts (PROTOCOL.md §0).</summary>
    internal static long? ChangeTime(JsonElement o, string key) =>
        Long(o, key) is { } ts && Wire.IsTime(ts) && Prop(o, key)!.Value.GetDouble() == ts ? ts : null;

    static int? Pixels(JsonElement o, string key) => Long(o, key) is { } length and > 0 and <= 1_000_000 ? (int)length : null;

    /// <summary>Keywords as they are stored (PROTOCOL.md §15.2), or null when there is no list. What is no text in it is left out.</summary>
    internal static string[]? ReadWords(JsonElement o) => Prop(o, "words") is { ValueKind: JsonValueKind.Array } words
        ? Search.CleanKeywords(words.EnumerateArray().Select(Text).OfType<string>()) : null;

    public static IEnumerable<JsonElement> Arr(JsonElement o, string key) =>
        Prop(o, key) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    public static MemberRecord? ReadMember(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var id = Ids.Norm(Str(e, "id"));
        if (!Guid.TryParseExact(id, "D", out _)) return null;
        // More than any device calls itself (§1). A record goes to every other device and into its list.
        string? Short(string key, int most)
        {
            var text = Str(e, key);
            return text is null || text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)];
        }
        return new MemberRecord(id, Short("name", 256) ?? "", Short("platform", 64) ?? "", Short("model", 256), Short("app", 64),
            ChangeTime(e, "addedAt") ?? 0, ChangeTime(e, "updatedAt") ?? 0, Bool(e, "removed") ?? false, ReadHistoryToken(Str(e, "historyToken")),
            B64u.Decode(Str(e, "key")) is { } key && NcCrypto.IsValidPublicKey(key) ? B64u.Encode(key) : null);
    }

    static string? ReadHistoryToken(string? value) => Guid.TryParseExact(value, "D", out var token) ? token.ToString("D") : null;

    /// <summary>Not more than one too many: checking an identity takes a moment.</summary>
    public static List<MemberRecord> ReadMembers(JsonElement o, string key) =>
        Arr(o, key).Take(Wire.MaxMembers + 1).Select(ReadMember).OfType<MemberRecord>().ToList();

    /// <summary>Whether <c>welcome.features</c> lists <paramref name="feature"/>.</summary>
    public static bool HasFeature(JsonElement o, string feature) =>
        Arr(o, "features").Any(x => Text(x) == feature);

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
                if (!Guid.TryParseExact(Text(item), "D", out var recipient)) return null;
                list.Add(recipient.ToString("D"));
            }
            recipients = list.ToArray();
        }
        if (Prop(e, "historyFor") is { ValueKind: JsonValueKind.Array } tokens && tokens.GetArrayLength() > Wire.MaxMembers) return null;
        var text = kind == "text";
        var code = text && Bool(e, "otp") == true;
        // A code is nothing else, and a snippet is never sensitive (§12.4).
        var snippet = text && !code && Bool(e, "snippet") == true;
        var sensitive = text && !code && !snippet && Str(e, "sensitive") is { Length: > 0 and <= 64 } what ? what : null;
        return new Clip(id, Long(e, "ts") ?? 0, src, kind, text ? Str(e, "text") : null, Str(e, "mime") is { Length: <= 64 } mime ? mime : null, Long(e, "size"),
            Str(e, "sha")?.ToLowerInvariant(), Pixels(e, "w"), Pixels(e, "h"),
            code ? true : null,
            recipients,
            Prop(e, "historyFor") is null ? null : Arr(e, "historyFor").Select(x => ReadHistoryToken(Text(x))).OfType<string>().ToArray(),
            Bool(e, "receipt"),
            // Malformed or oversized formats are dropped, the clip is kept; codes never carry formats (§12.5).
            text && !code ? ValidHtml(Str(e, "html")) : null,
            text && !code ? ValidRtf(Str(e, "rtf")) : null,
            sensitive,
            snippet ? true : null,
            // Codes, sensitive text and snippets do not say where they are from (§14.1).
            code || sensitive is not null || snippet ? null : GroupRules.AppName(Str(e, "app")),
            snippet && Guid.TryParseExact(Str(e, "replaces"), "D", out var replaced) && replaced.ToString("D") != id ? replaced.ToString("D") : null);
    }

    /// <summary>Deletions. One without a proper id or with a time that does not count is left out.</summary>
    public static List<IdTs> ReadIdTs(JsonElement o, string key) => Arr(o, key)
        .Select(x => Ids.Read(Str(x, "id")) is { } id && ChangeTime(x, "ts") is { } ts ? new IdTs(id, ts, Bool(x, "back") == true) : null).OfType<IdTs>().ToList();

    public static List<Endpoint> ReadEndpoints(JsonElement o, string key) =>
        Arr(o, key).Select(x => new Endpoint(Str(x, "h") ?? "", (int)(Long(x, "p") ?? 0)))
            .Where(a => a.H.Length > 0 && a.P is > 0 and < 65536).ToList();
}
