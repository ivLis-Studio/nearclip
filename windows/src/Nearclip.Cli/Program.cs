// Headless Nearclip peer for cross-implementation tests (PROTOCOL.md §9).
//   Nearclip.Cli --state <dir> --name <name> [--port <n>] [--tailnet <dir> [--tailnet-control <url>]] [--platform <pf>] [--model <name>]
//                [--app-version <version>] [--live-retry <seconds>] [--local-time <weekday>,<minute>,<second>] [--retention <text>,<images>]
// One JSON event per line on stdout, one JSON command per line on stdin, free-form log on stderr.
using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Nearclip.Core;

string? stateDir = null;
var name = "Nearclip CLI";
var port = 0;
string? tailnetDir = null;
string? tailnetControl = null;
var platform = "cli";
var model = "dotnet";
var appVersion = "1.10.0";
var liveRetry = 0;
var retention = (Text: 30, Images: 30);
// What this device's clock is ahead of the real one, for the hours of a rule (PROTOCOL.md §14.5).
var clockShift = TimeSpan.Zero;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--state" when i + 1 < args.Length: stateDir = args[++i]; break;
        case "--name" when i + 1 < args.Length: name = args[++i]; break;
        case "--port" when i + 1 < args.Length: port = int.TryParse(args[++i], out var p) ? p : 0; break;
        case "--tailnet" when i + 1 < args.Length: tailnetDir = args[++i]; break;
        case "--tailnet-control" when i + 1 < args.Length: tailnetControl = args[++i]; break;
        // Demo flags, like the Swift CLI: look like that kind of device, for example "ios" and "iPad".
        case "--platform" when i + 1 < args.Length: platform = args[++i]; break;
        case "--model" when i + 1 < args.Length: model = args[++i]; break;
        case "--app-version" when i + 1 < args.Length: appVersion = args[++i]; break;
        case "--live-retry" when i + 1 < args.Length && int.TryParse(args[i + 1], out var seconds): i++; liveRetry = seconds; break;
        case "--local-time" when i + 1 < args.Length && args[i + 1].Split(',') is [var day, var minute, var second] &&
            int.TryParse(day, out var d) && int.TryParse(minute, out var m) && int.TryParse(second, out var s): i++; clockShift = ShiftTo(d, m, s); break;
        case "--retention" when i + 1 < args.Length && args[i + 1].Split(',') is [var texts, var images] && int.TryParse(texts, out var textDays) &&
            int.TryParse(images, out var imageDays): i++; retention = (textDays, imageDays); break;
        default: Usage(); break;
    }
}
if (stateDir is null) Usage();

var stdout = Console.OpenStandardOutput();
var outLock = new object();
var writerOptions = new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

void Emit(Action<Utf8JsonWriter> body)
{
    var buffer = new ArrayBufferWriter<byte>();
    using (var w = new Utf8JsonWriter(buffer, writerOptions))
    {
        w.WriteStartObject();
        body(w);
        w.WriteEndObject();
    }
    lock (outLock)
    {
        stdout.Write(buffer.WrittenSpan);
        stdout.WriteByte((byte)'\n');
        stdout.Flush();
    }
}

void Log(string s) => Console.Error.WriteLine(s);

void WriteClip(Utf8JsonWriter w, StoredClip sc, bool? live)
{
    var c = sc.Clip;
    w.WriteString("id", c.Id);
    w.WriteString("src", c.Src);
    w.WriteString("kind", c.Kind);
    if (live is { } l) w.WriteBoolean("live", l);
    w.WriteNumber("ts", c.Ts);
    if (c.Text is not null) w.WriteString("text", c.Text);
    if (c.Size is { } size) w.WriteNumber("size", size);
    if (c.Sha is not null) w.WriteString("sha", c.Sha);
    if (c.Mime is not null) w.WriteString("mime", c.Mime);
    if (c.IsCode) w.WriteBoolean("otp", true);
    // PROTOCOL.md §9, section 12 additions.
    if (c.Html is not null) w.WriteString("html", c.Html);
    if (c.Rtf is not null) w.WriteString("rtf", c.Rtf);
    if (c.IsSensitive) w.WriteString("sensitive", c.Sensitive);
    if (c.IsSnippet) w.WriteBoolean("snippet", true);
    if (sc.Pinned) w.WriteBoolean("pinned", true);
    // Section 14 additions.
    if (c.App is not null) w.WriteString("app", c.App);
    if (c.Replaces is not null) w.WriteString("replaces", c.Replaces);
    if (sc.Folder.Length > 0) w.WriteString("folder", sc.Folder);
    if (sc.Title is not null) w.WriteString("title", sc.Title);
    // Section 15 additions.
    if (sc.Keywords.Length > 0) WriteTexts(w, "keywords", sc.Keywords);
    if (sc.HasLinkPicture) w.WriteString("linkPicture", sc.LinkPicture);
}

void WriteTexts(Utf8JsonWriter w, string key, IEnumerable<string> texts)
{
    w.WriteStartArray(key);
    foreach (var text in texts) w.WriteStringValue(text);
    w.WriteEndArray();
}

void WriteMembers(Utf8JsonWriter w, IEnumerable<MemberRecord> members, IReadOnlyDictionary<string, string> repair, IReadOnlySet<string> waiting)
{
    w.WriteStartArray("members");
    foreach (var m in members)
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
        if (repair.GetValueOrDefault(m.Id) is { } needed) w.WriteString("repair", needed);
        if (waiting.Contains(m.Id)) w.WriteBoolean("waiting", true);
        w.WriteEndObject();
    }
    w.WriteEndArray();
}

NearclipNode node;
try
{
    node = new NearclipNode(new NearclipNode.Options
    {
        StateDirectory = Path.GetFullPath(stateDir!),
        DeviceName = name,
        Platform = platform,
        AppVersion = appVersion,
        Model = model,
        Port = port,
        SecretStore = new FileSecretStore(Path.Combine(Path.GetFullPath(stateDir!), "secrets")),
        Tailnet = tailnetDir is null ? null : new TailnetOptions(Path.GetFullPath(tailnetDir), tailnetControl,
            Path.Combine(Path.GetFullPath(tailnetDir), "tailnet.log"), TestMode: tailnetControl is not null),
        // A member that missed a key rotation counts as needing pairing again at once (PROTOCOL.md §12.8).
        RepairGrace = TimeSpan.Zero,
        LiveRetry = TimeSpan.FromSeconds(liveRetry),
        LocalTime = ms => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime + clockShift,
    });
}
catch (Exception e)
{
    Log("init failed: " + e);
    return 1;
}

void EmitRules(IReadOnlyList<RuleItem> rules) => Emit(w => { w.WriteString("ev", "rules"); WireJson.WriteRules(w, rules); });

void EmitFolderRules()
{
    var rules = node.KeptFolderRules;
    Emit(w =>
    {
        w.WriteString("ev", "autofolders");
        w.WriteStartArray("items");
        foreach (var rule in rules) WireJson.WriteFolderRule(w, rule);
        w.WriteEndArray();
    });
}

void EmitClip(StoredClip sc, bool live, bool apply) =>
    Emit(w => { w.WriteString("ev", "clip"); w.WriteBoolean("apply", apply); WriteClip(w, node.WithFormats(sc), live); });

void EmitTailnet(TailnetStatus st) => Emit(w =>
{
    w.WriteString("ev", "tailnet"); w.WriteString("state", st.State); w.WriteString("ip", st.Ip ?? ""); w.WriteNumber("peers", st.Peers.Count);
});
var lastTailnet = "";
// How this peer answers when it is asked to open a link (PROTOCOL.md §9, section 13 additions).
var openAnswer = OpenResult.Opened;
// Images whose recognized text was reported, so that other changes of the clip do not report it again.
var imagesRead = node.Snapshot().History.Where(c => c.ImageText is not null).Select(c => c.Id).ToHashSet();

/// <summary>Decrypted copies of a completed copied batch, in --state (PROTOCOL.md §9 <c>file_batch</c>).</summary>
List<(FileTransfer File, string Path)> ExportBatch(string batch, IReadOnlyList<FileTransfer> files)
{
    var dir = Path.Combine(Path.GetFullPath(stateDir!), "batches", batch);
    Directory.CreateDirectory(dir);
    var exported = new List<(FileTransfer, string)>();
    foreach (var file in files)
    {
        var path = Path.Combine(dir, file.Name);
        for (var n = 2; File.Exists(path); n++)
            path = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(file.Name)} ({n}){Path.GetExtension(file.Name)}");
        try
        {
            using var output = File.Create(path);
            node.ExportReceivedFile(file.Id, output);
        }
        catch (Exception e)
        {
            Log("export failed: " + e.Message);
            path = "";
        }
        exported.Add((file, path));
    }
    return exported;
}

node.Event += ev =>
{
    switch (ev)
    {
        case NodeEvent.Ready r:
            Emit(w => { w.WriteString("ev", "ready"); w.WriteString("id", node.DeviceId); w.WriteNumber("port", r.Port); w.WriteString("group", r.GroupId); w.WriteString("gt", r.GroupTag); });
            break;
        case NodeEvent.TicketCreated t:
            Emit(w => { w.WriteString("ev", "ticket"); w.WriteString("uri", t.Ticket.Uri); w.WriteString("link", t.Ticket.Link); });
            break;
        case NodeEvent.PairCode c:
            Emit(w => { w.WriteString("ev", "pair_sas"); w.WriteString("sas", c.Code); w.WriteBoolean("confirmOffer", c.ConfirmOffer); w.WriteBoolean("merge", c.Merge); });
            break;
        case NodeEvent.PairPromptShown p:
            Emit(w => { w.WriteString("ev", "pair_prompt"); w.WriteString("peer", p.Prompt.PeerId); w.WriteString("name", p.Prompt.Name); w.WriteString("sas", p.Prompt.Code);
                w.WriteStartArray("waiting"); foreach (var n in p.Prompt.Waiting ?? []) w.WriteStringValue(n); w.WriteEndArray(); });
            break;
        case NodeEvent.Paired p:
            Emit(w => { w.WriteString("ev", "paired"); w.WriteString("group", p.GroupId); w.WriteString("peer", p.PeerId); });
            break;
        case NodeEvent.PairFailed f:
            Emit(w => { w.WriteString("ev", "pair_failed"); w.WriteString("reason", f.Reason); });
            break;
        case NodeEvent.PeerUp u:
            Emit(w =>
            {
                w.WriteString("ev", "peer_up"); w.WriteString("id", u.Member.Id); w.WriteString("name", u.Member.Name);
                w.WriteString("route", u.Route == PeerRoute.Remote ? "remote" : "lan");
            });
            break;
        case NodeEvent.PeerDown d:
            Emit(w => { w.WriteString("ev", "peer_down"); w.WriteString("id", d.Id); });
            break;
        case NodeEvent.PeerStatus p:
            Emit(w =>
            {
                w.WriteString("ev", "peer_status"); w.WriteString("id", p.Id);
                if (p.Battery is { } battery) { w.WriteNumber("battery", battery.Level); w.WriteBoolean("charging", battery.Charging); }
                else w.WriteNull("battery");
            });
            break;
        case NodeEvent.OpenRequest r:
            Emit(w => { w.WriteString("ev", "open_request"); w.WriteString("from", r.From); w.WriteString("url", r.Url); });
            node.AnswerOpen(r.Id, openAnswer);
            break;
        case NodeEvent.ClipUpdated { Clip: { ImageText: { } imageText } read } when imagesRead.Add(read.Id):
            Emit(w => { w.WriteString("ev", "image_text"); w.WriteString("id", read.Id); w.WriteString("text", imageText); });
            break;
        case NodeEvent.FoldersChanged f:
            foreach (var c in f.Clips) Emit(w => { w.WriteString("ev", "folder"); w.WriteString("id", c.Id); w.WriteString("name", c.Folder); });
            break;
        case NodeEvent.TitlesStored t:
            foreach (var c in t.Clips) Emit(w => { w.WriteString("ev", "title"); w.WriteString("id", c.Id); w.WriteString("title", c.Title); });
            break;
        case NodeEvent.KeywordsChanged k:
            foreach (var c in k.Clips) Emit(w => { w.WriteString("ev", "keywords"); w.WriteString("id", c.Id); WriteTexts(w, "words", c.Keywords); });
            break;
        case NodeEvent.LinkPictureStored p:
            Emit(w => { w.WriteString("ev", "link_picture"); w.WriteString("id", p.Clip.Id); w.WriteString("sha", p.Clip.LinkPicture); });
            break;
        case NodeEvent.RulesChanged r:
            EmitRules(r.Rules);
            break;
        case NodeEvent.FolderRulesChanged:
            EmitFolderRules();
            break;
        case NodeEvent.ClipAdded { Local: false } a:
            EmitClip(a.Clip, a.Live, a.Apply);
            break;
        case NodeEvent.HistoryAdded h:
            foreach (var c in h.Clips) EmitClip(c, live: false, apply: false);
            break;
        case NodeEvent.HistoryProgress h:
            Emit(w =>
            {
                w.WriteString("ev", "history_progress"); w.WriteString("peer", h.Peer); w.WriteNumber("received", h.Received); w.WriteNumber("total", h.Total);
                if (h.Done) w.WriteBoolean("done", true);
            });
            break;
        case NodeEvent.TakenBack t:
            Emit(w => { w.WriteString("ev", "taken_back"); WriteTexts(w, "ids", t.Ids); });
            break;
        case NodeEvent.TransferChanged tc:
            Emit(w =>
            {
                var t = tc.Transfer;
                w.WriteString("ev", "transfer");
                w.WriteString("id", t.Id);
                w.WriteString("from", t.From);
                w.WriteString("state", t.StateName);
                w.WriteNumber("received", t.Received);
                w.WriteNumber("total", t.Total);
                if (t.Reason is { } r) w.WriteString("reason", r);
            });
            break;
        case NodeEvent.ClipsDeleted d:
            foreach (var id in d.Ids) Emit(w => { w.WriteString("ev", "deleted"); w.WriteString("id", id); });
            break;
        case NodeEvent.MembersChanged m:
            Emit(w => { w.WriteString("ev", "members"); WriteMembers(w, m.Members, m.Repair, m.Waiting); });
            break;
        case NodeEvent.BatchCompleted b:
        {
            var exported = ExportBatch(b.Batch, b.Files);
            Emit(w =>
            {
                w.WriteString("ev", "file_batch");
                w.WriteString("batch", b.Batch);
                w.WriteString("from", b.From);
                w.WriteBoolean("apply", b.Apply);
                w.WriteStartArray("files");
                foreach (var (file, path) in exported)
                {
                    w.WriteStartObject();
                    w.WriteString("id", file.Id); w.WriteString("name", file.Name); w.WriteNumber("size", file.Size);
                    w.WriteString("sha", file.Sha); w.WriteString("path", path);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
            break;
        }
        case NodeEvent.Left l:
            Emit(w => { w.WriteString("ev", "left"); w.WriteString("reason", l.Reason); });
            break;
        case NodeEvent.TooLarge t:
            Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "too large: " + t.Kind); });
            break;
        case NodeEvent.TailnetChanged tc:
        {
            var key = $"{tc.Status.State}|{tc.Status.Ip}|{tc.Status.Peers.Count}";
            if (key != lastTailnet)
            {
                lastTailnet = key;
                EmitTailnet(tc.Status);
            }
            break;
        }
        case NodeEvent.Log l:
            Log(l.Message);
            break;
    }
};

if (node.Snapshot().DeviceName != name) node.Rename(name);
if (tailnetDir is not null) node.SetRemoteEnabled(true);
node.SetRetention(retention.Text, retention.Images);
node.Start();

var quitting = 0;
void Quit()
{
    if (Interlocked.Exchange(ref quitting, 1) != 0) return;
    node.Stop();
    Thread.Sleep(200);
    Environment.Exit(0);
}

void Handle(string cmd, JsonElement o)
{
    switch (cmd)
    {
        case "open":
            if (WireJson.Str(o, "peer") is { } openOn && WireJson.Str(o, "url") is { } url) _ = OpenAsync(url, openOn);
            else Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "open needs peer and url"); });
            break;
        case "open_answer":
            openAnswer = WireJson.ReadOpenResult(WireJson.Str(o, "result"));
            break;
        case "open_links":
            node.SetOpensLinks(WireJson.Bool(o, "on") ?? true);
            break;
        case "battery":
            node.SetBattery((int?)WireJson.Long(o, "level"), WireJson.Bool(o, "charging") ?? false);
            break;
        case "image_text":
            if (WireJson.Str(o, "id") is not { } imageId || WireJson.Str(o, "text") is not { } recognized || !node.StoreImageText(recognized, imageId))
                Log("image_text: no such image, or it has a result already");
            break;
        case "photo_location":
            node.SetRemovesPhotoLocation(WireJson.Bool(o, "remove") ?? true);
            break;
        case "check":
            _ = CheckAsync();
            break;
        case "text_tools":
            RunTextTool(o);
            break;
        case "vector":
            RunVector(o);
            break;
        case "ticket":
            node.CreateTicket();
            break;
        case "pair_qr":
            if (PairingInvite.TryParse(WireJson.Str(o, "uri")) is { } invite) node.Join(invite, WireJson.Bool(o, "includeHistory") ?? true);
            else Emit(w => { w.WriteString("ev", "pair_failed"); w.WriteString("reason", "bad_uri"); });
            break;
        case "pair_code":
            if (WireJson.Str(o, "host") is { } host && WireJson.Long(o, "port") is { } pc) node.PairWithCode(host, (int)pc, WireJson.Bool(o, "includeHistory") ?? true);
            else Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "pair_code needs host and port"); });
            break;
        case "confirm_offer":
            if (WireJson.Str(o, "sas") is { } code) node.ConfirmOffer(code);
            break;
        case "cancel_join": node.CancelJoin(); break;
        case "leave": node.LeaveGroup(); break;
        case "accept":
            node.AnswerPairPrompt(true, WireJson.Str(o, "peer"));
            break;
        case "decline":
            node.AnswerPairPrompt(false, WireJson.Str(o, "peer"));
            break;
        case "connect":
            if (WireJson.Str(o, "host") is { } h && WireJson.Long(o, "port") is { } cp) node.Connect(h, (int)cp);
            else Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "connect needs host and port"); });
            break;
        case "policy":
            if (WireJson.Str(o, "peer") is { } target) {
                node.SetPolicy(target, new SyncPolicy(WireJson.Bool(o,"send") ?? true, WireJson.Bool(o,"receive") ?? true,
                    WireJson.Bool(o,"images") ?? true, WireJson.Bool(o,"codes") ?? true));
                Emit(w => { w.WriteString("ev","policy"); w.WriteString("peer",target); });
            }
            break;
        case "send_text":
            // Formats travel with the clip (§12.5); the CLI always runs the sensitive-text detector (§12.6).
            if (WireJson.Str(o, "text") is { } text)
                node.SendText(text, WireJson.Bool(o, "otp") == true, WireJson.Str(o, "peer"), WireJson.Bool(o, "receipt") == true,
                    WireJson.Str(o, "html"), B64u.Decode(WireJson.Str(o, "rtf")), detectSensitive: true, app: WireJson.Str(o, "app"));
            break;
        case "clear":
            node.ClearHistory();
            break;
        case "pin":
            if (WireJson.Str(o, "id") is { } pinId) node.SetPinned(pinId, WireJson.Bool(o, "pinned") ?? true);
            break;
        case "snippet":
            if (WireJson.Str(o, "text") is { } snippetText && node.SaveSnippet(snippetText) is { } snippet)
                Emit(w => { w.WriteString("ev", "snippet"); w.WriteString("id", snippet.Id); });
            else Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "snippet needs text"); });
            break;
        case "edit_snippet":
            if (WireJson.Str(o, "id") is { } editedId && WireJson.Str(o, "text") is { } editedText && node.EditSnippet(editedId, editedText) is { } edited)
                Emit(w => { w.WriteString("ev", "snippet"); w.WriteString("id", edited.Id); });
            else Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "edit_snippet needs the id of a snippet and text"); });
            break;
        case "folder":
            node.SetFolder(Texts(o, "ids"), WireJson.Str(o, "name") ?? "");
            break;
        case "title":
            if (WireJson.Str(o, "id") is not { } linkId || WireJson.Str(o, "title") is not { } title || !node.SetTitle(linkId, title))
                Log("title: no such link, or it has a title already");
            break;
        case "keywords":
            node.SetKeywords(Texts(o, "ids"), Texts(o, "words"));
            break;
        case "link_picture":
            if (WireJson.Str(o, "id") is not { } picturedId || B64u.Decode(WireJson.Str(o, "data")) is not { } jpeg || !node.SetLinkPicture(picturedId, jpeg))
                Log("link_picture: no small JPEG, no such link, or it has a picture already");
            break;
        case "rule":
            if (WireJson.Str(o, "device") is { } device && GroupRules.CleanRule(o) is { } rule) node.SetRule(device, rule);
            else Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "rule needs device, and valid kinds and when"); });
            break;
        case "rules":
            EmitRules(node.Rules);
            break;
        case "local_time":
            clockShift = WireJson.Long(o, "weekday") is { } weekday
                ? ShiftTo((int)weekday, (int)(WireJson.Long(o, "minute") ?? 0), (int)(WireJson.Long(o, "second") ?? 0)) : TimeSpan.Zero;
            break;
        case "retention":
            node.SetRetention((int)(WireJson.Long(o, "text") ?? 0), (int)(WireJson.Long(o, "images") ?? 0));
            break;
        case "whole_history":
            if (!node.GetWholeHistory()) Log("whole_history: no device is connected that can send it");
            break;
        case "autofolder":
            if (WireJson.Prop(o, "rule") is not { ValueKind: JsonValueKind.Object } given || AutoFolders.Read(given) is not { } folderRule || !node.SetFolderRule(folderRule))
                Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "autofolder needs a rule with an id, and with a folder also something that has to fit"); });
            break;
        case "autofolders":
            EmitFolderRules();
            break;
        case "sort_history":
        {
            var sorted = node.SortHistory(WireJson.Str(o, "id") ?? "");
            Emit(w => { w.WriteString("ev", "sorted"); w.WriteNumber("count", sorted); });
            break;
        }
        case "fill":
        {
            if (WireJson.Prop(o, "items") is null)
            {
                var (count, days) = ((int)(WireJson.Long(o, "count") ?? 0), (int)(WireJson.Long(o, "days") ?? 1));
                node.Fill(count, days);
                Emit(w => { w.WriteString("ev", "filled"); w.WriteNumber("count", count); });
                break;
            }
            var filling = WireJson.Arr(o, "items").Select(Filling).ToList();
            if (filling.Any(f => f.Clip.IsImage && f.Image is null)) { Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "cannot read image"); }); break; }
            node.Fill(filling);
            Emit(w => { w.WriteString("ev", "filled"); w.WriteNumber("count", filling.Count); WriteTexts(w, "ids", filling.Select(f => f.Clip.Id)); });
            break;
        }
        case "count":
        {
            var history = node.Snapshot().History;
            Emit(w =>
            {
                w.WriteString("ev", "count");
                w.WriteNumber("texts", history.Count(c => !c.Pinned && !c.Clip.IsImage));
                w.WriteNumber("images", history.Count(c => !c.Pinned && c.Clip.IsImage));
                w.WriteNumber("pinned", history.Count(c => c.Pinned));
                w.WriteString("x", HistoryDigest.Of(history.Select(c => (c.Id, c.Clip.Ts))).All);
            });
            break;
        }
        case "auto_receive":
            node.SetAutoReceive(WireJson.Long(o, "wifi"), WireJson.Long(o, "mobile"));
            break;
        case "metered":
            node.SetMetered(WireJson.Bool(o, "on") ?? true, everySession: true);
            break;
        case "backup":
            if (WireJson.Str(o, "path") is { } backupPath && WireJson.Str(o, "password") is { } newPassword) Backup(backupPath, newPassword, WireJson.Bool(o, "images") ?? true);
            else Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "backup needs path and password"); });
            break;
        case "restore":
            if (WireJson.Str(o, "path") is { } backupFile && WireJson.Str(o, "password") is { } password) Restore(backupFile, password);
            else Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "restore needs path and password"); });
            break;
        case "copy_files":
        {
            // A copied folder goes as <name>.zip (§12.7).
            var files = new List<(string Path, string Name)>();
            foreach (var item in Texts(o, "paths"))
            {
                var full = Path.GetFullPath(item);
                if (Directory.Exists(full))
                {
                    var zip = Path.Combine(Path.GetFullPath(stateDir!), "zip-" + Guid.NewGuid().ToString("N") + ".zip");
                    System.IO.Compression.ZipFile.CreateFromDirectory(full, zip);
                    files.Add((zip, Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar)) + ".zip"));
                }
                else files.Add((full, Path.GetFileName(full)));
            }
            var batch = files.Count == 0 ? null : node.OfferCopiedFiles(files);
            if (batch is null) Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "cannot copy these files"); });
            else Emit(w =>
            {
                w.WriteString("ev", "batch_queued");
                w.WriteString("batch", batch.Batch);
                w.WriteStartArray("ids");
                foreach (var id in batch.Ids) w.WriteStringValue(id);
                w.WriteEndArray();
            });
            break;
        }
        case "accept_batch":
            if (WireJson.Str(o, "batch") is { } acceptBatch)
                foreach (var (id, accepted) in node.AcceptBatch(acceptBatch))
                    Emit(w => { w.WriteString("ev", "file_answered"); w.WriteString("id", id); w.WriteBoolean("accepted", accepted); });
            break;
        case "usage":
        {
            var usage = node.Usage();
            Emit(w =>
            {
                w.WriteString("ev", "usage");
                w.WriteNumber("files", usage.Files); w.WriteNumber("fileBytes", usage.FileBytes);
                w.WriteNumber("images", usage.Images); w.WriteNumber("imageBytes", usage.ImageBytes);
            });
            break;
        }
        case "detect":
        {
            var kind = SensitiveText.Detect(WireJson.Str(o, "text"));
            Emit(w =>
            {
                w.WriteString("ev", "detected");
                if (kind is null) w.WriteNull("kind"); else w.WriteString("kind", kind);
            });
            break;
        }
        case "send_image":
        {
            if (ReadFile(WireJson.Str(o, "path")) is not { } data) { Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "cannot read image"); }); break; }
            node.SendImage(data, WireJson.Str(o, "mime") ?? "image/png", id: WireJson.Str(o, "id"), recipient: WireJson.Str(o, "peer"), requestReceipt: WireJson.Bool(o, "receipt") == true);
            break;
        }
        case "retry_clip":
            var retried = WireJson.Str(o, "id") is { } retryId && node.RetryClip(retryId);
            Emit(w => { w.WriteString("ev", "clip_retried"); w.WriteBoolean("ok", retried); });
            break;
        case "send_file":
            if (WireJson.Str(o, "path") is { } source && WireJson.Str(o, "peer") is { } to)
            {
                try
                {
                    var id = node.QueueFile(source, to);
                    Emit(w => { w.WriteString("ev", "file_queued"); w.WriteString("id", id); });
                }
                catch (Exception e)
                {
                    Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", e.Message); });
                }
            }
            break;
        case "list_files":
            Emit(w =>
            {
                w.WriteString("ev", "files");
                w.WriteStartArray("files");
                foreach (var file in node.FileTransfers())
                {
                    w.WriteStartObject();
                    w.WriteString("id", file.Id); w.WriteString("peer", file.Peer); w.WriteString("name", file.Name);
                    w.WriteNumber("size", file.Size); w.WriteNumber("bytes", file.Bytes); w.WriteString("status", file.Status);
                    w.WriteBoolean("inLibrary", file.InLibrary); w.WriteBoolean("hidden", file.Hidden); w.WriteString("wait", file.WaitReason);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
            break;
        case "accept_file":
            if (WireJson.Str(o, "id") is { } offered)
            {
                var accepted = node.AcceptFile(offered);
                Emit(w => { w.WriteString("ev", "file_answered"); w.WriteString("id", offered); w.WriteBoolean("accepted", accepted); });
            }
            break;
        case "cancel_file":
            if (WireJson.Str(o, "id") is { } pending) node.CancelFile(pending);
            break;
        case "hide_file":
            if (WireJson.Str(o, "id") is { } toHide) node.DismissFile(toHide);
            break;
        case "delete_file":
            if (WireJson.Str(o, "id") is { } toDelete) node.DeleteReceivedFile(toDelete);
            break;
        case "received_file":
            if (WireJson.Str(o, "id") is { } received)
            {
                var file = Path.Combine(stateDir!, "file-export-" + Guid.NewGuid().ToString("D") + ".bin");
                try
                {
                    using var output = File.Create(file);
                    node.ExportReceivedFile(received, output);
                }
                catch (Exception) { File.Delete(file); file = ""; }
                Emit(w => { w.WriteString("ev", "file_path"); w.WriteString("id", received); w.WriteString("path", file); });
            }
            break;
        case "announce_image":
        {
            var id = node.AnnounceImage();
            Emit(w => { w.WriteString("ev", "announced"); w.WriteString("id", id); });
            break;
        }
        case "cancel_image":
            if (WireJson.Str(o, "id") is { } cancelId) node.CancelImage(cancelId);
            break;
        case "delete":
            if (WireJson.Str(o, "id") is { } did) node.Delete([did], back: WireJson.Bool(o, "back") == true);
            break;
        case "remove":
            if (WireJson.Str(o, "peer") is { } peer) node.RemoveMember(peer);
            break;
        case "rename":
            if (WireJson.Str(o, "name") is { } n) node.Rename(n);
            break;
        case "list":
        {
            var snap = node.Snapshot();
            var clips = snap.History.Where(c => c.GroupId == snap.GroupId && !c.LocalOnly).ToList();
            Emit(w =>
            {
                w.WriteString("ev", "history");
                w.WriteStartArray("clips");
                foreach (var c in clips)
                {
                    w.WriteStartObject();
                    WriteClip(w, node.WithFormats(c), null);
                    if (c.Delivered == true) w.WriteBoolean("delivered", true);
                    if (c.Refused is not null) w.WriteString("refused", c.Refused);
                    if (c.ImageText is not null) w.WriteString("imageText", c.ImageText);
                    if (c.RestoredAt is not null) w.WriteBoolean("restored", true);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
            break;
        }
        case "members":
        {
            var snap = node.Snapshot();
            Emit(w => { w.WriteString("ev", "members"); WriteMembers(w, snap.Members, snap.Repair, snap.Waiting); });
            break;
        }
        case "tailnet":
            EmitTailnet(node.Snapshot().Tailnet);
            break;
        case "quit":
            Quit();
            break;
        default:
            Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "unknown command " + cmd); });
            break;
    }
}

Console.CancelKeyPress += (_, e) => { e.Cancel = true; Quit(); };
var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
while (stdin.ReadLine() is { } line)
{
    var trimmed = line.Trim();
    if (trimmed.Length == 0) continue;
    try
    {
        using var doc = JsonDocument.Parse(trimmed);
        if (WireJson.Str(doc.RootElement, "cmd") is not { } cmd)
        {
            Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "bad command"); });
            continue;
        }
        Handle(cmd, doc.RootElement);
    }
    catch (JsonException)
    {
        Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "bad command"); });
    }
}
Quit();
return 0;

static List<string> Texts(JsonElement o, string key) =>
    WireJson.Arr(o, key).Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();

static byte[]? ReadFile(string? path)
{
    try { return path is null ? null : File.ReadAllBytes(path); }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
}

// An item for "fill", which was copied some time ago, here or on another device.
(Clip Clip, byte[]? Image) Filling(JsonElement item)
{
    var clip = new Clip(Ids.New(), WireJson.Long(item, "ts") ?? 0, WireJson.Str(item, "src") ?? node.DeviceId, "text", App: WireJson.Str(item, "app"));
    if (WireJson.Str(item, "path") is not { } path) return (clip with { Text = WireJson.Str(item, "text") ?? "" }, null);
    var image = ReadFile(path);
    return (clip with
    {
        Kind = "image", Mime = WireJson.Str(item, "mime") ?? "image/png", Size = image?.Length, Sha = Hex.Encode(SHA256.HashData(image ?? [])), W = (int?)WireJson.Long(item, "w"),
        H = (int?)WireJson.Long(item, "h"),
    }, image);
}

async Task OpenAsync(string url, string peer)
{
    var result = await node.OpenLinkAsync(url, peer);
    Emit(w => { w.WriteString("ev", "open_result"); w.WriteString("result", WireJson.OpenResultName(result)); });
}

async Task CheckAsync()
{
    var members = await node.CheckConnectionsAsync();
    Emit(w =>
    {
        w.WriteString("ev", "check");
        w.WriteStartArray("members");
        foreach (var m in members)
        {
            w.WriteStartObject();
            w.WriteString("id", m.Id);
            w.WriteString("state", m.State.ToString().ToLowerInvariant());
            if (m.Route is { } route) w.WriteString("route", route == PeerRoute.Remote ? "remote" : "lan");
            w.WriteEndObject();
        }
        w.WriteEndArray();
    });
}

void RunTextTool(JsonElement o)
{
    var fn = WireJson.Str(o, "fn");
    var text = WireJson.Str(o, "text") ?? "";
    Action<Utf8JsonWriter>? result = null;
    switch (fn)
    {
        case "link":
            result = w => w.WriteStringValue(TextTools.CleanLink(text));
            break;
        case "color":
            var color = TextTools.Color(text);
            result = w =>
            {
                if (color is null) { w.WriteNullValue(); return; }
                w.WriteStartObject();
                w.WriteString("hex", color.Hex); w.WriteString("rgb", color.Rgb); w.WriteString("hsl", color.Hsl);
                w.WriteEndObject();
            };
            break;
        case "fill":
            var values = new Dictionary<string, string>();
            if (WireJson.Prop(o, "values") is { ValueKind: JsonValueKind.Object } given)
                foreach (var p in given.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String) values[p.Name] = p.Value.GetString()!;
            result = w => w.WriteStringValue(TextTools.Fill(text, values));
            break;
        case "actions" when DateOnly.TryParseExact(WireJson.Str(o, "today"), "yyyy-MM-dd", out var today):
            result = w =>
            {
                w.WriteStartArray();
                foreach (var action in TextTools.Actions(text, today))
                {
                    w.WriteStartObject();
                    w.WriteString("kind", action.Kind); w.WriteString("value", action.Value);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            };
            break;
    }
    if (result is null) Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "text_tools needs fn (link, color, fill or actions) and its fields"); });
    else Emit(w => { w.WriteString("ev", "text_tools"); w.WritePropertyName("out"); result(w); });
}

/// <summary>How far the clock has to move to show this moment of the week (weekday 1 is Monday).</summary>
static TimeSpan ShiftTo(int weekday, int minute, int second)
{
    var now = DateTime.Now;
    var monday = now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7));
    return monday.AddDays(weekday - 1).AddMinutes(minute).AddSeconds(second) - now;
}

void Backup(string path, string password, bool images)
{
    try
    {
        var made = node.SaveBackup(path, password, images);
        Emit(w => { w.WriteString("ev", "backup"); w.WriteNumber("clips", made.Clips); w.WriteNumber("images", made.Images); });
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Emit(w => { w.WriteString("ev", "backup"); w.WriteString("error", e.Message); });
    }
}

void Restore(string path, string password)
{
    try
    {
        using var backup = NearclipNode.ReadBackup(File.OpenRead(path), password);
        var result = node.RestoreBackup(backup);
        Emit(w =>
        {
            w.WriteString("ev", "restored");
            w.WriteNumber("added", result.Added); w.WriteNumber("known", result.Known); w.WriteNumber("skipped", result.Skipped);
        });
    }
    catch (Exception e) when (e is BackupException or IOException or UnauthorizedAccessException)
    {
        var error = e is BackupException { Error: var reason } ? reason : BackupError.Damaged;
        Emit(w => { w.WriteString("ev", "restored"); w.WriteString("error", error.ToString().ToLowerInvariant()); });
    }
}

void RunVector(JsonElement o)
{
    var text = WireJson.Str(o, "text") ?? "";
    int Number(string key) => (int)(WireJson.Long(o, key) ?? 0);
    DateOnly Day(JsonElement from, string key) => DateOnly.TryParseExact(WireJson.Str(from, key), "yyyy-MM-dd", out var day) ? day : default;
    static ItemKind[] Kinds(JsonElement item) => Texts(item, "kinds").Select(k => Enum.Parse<ItemKind>(k, ignoreCase: true)).ToArray();
    Action<Utf8JsonWriter>? result = null;
    switch (WireJson.Str(o, "fn"))
    {
        case "folder_name":
            result = w => w.WriteStringValue(GroupRules.FolderName(text));
            break;
        case "is_link":
            result = w => w.WriteBooleanValue(GroupRules.IsLink(text));
            break;
        case "to_read":
            result = w => w.WriteStringValue(LinkTitles.AddressToRead(text));
            break;
        case "clean_rule" when WireJson.Prop(o, "rule") is { } given:
            var clean = GroupRules.CleanRule(given);
            result = w =>
            {
                if (clean is null) { w.WriteNullValue(); return; }
                w.WriteStartObject();
                WireJson.WriteRule(w, clean);
                w.WriteEndObject();
            };
            break;
        case "allows" when WireJson.Prop(o, "rule") is { } ruled && GroupRules.CleanRule(ruled) is { } rule && Enum.TryParse<RuleKind>(WireJson.Str(o, "kind"), ignoreCase: true, out var kind):
            result = w => w.WriteBooleanValue(GroupRules.Allows(rule, kind, Number("weekday"), Number("minute"), Number("slack")));
            break;
        case "reception":
            result = w => w.WriteStringValue(GroupRules.Reception(WireJson.Long(o, "size") ?? 0, WireJson.Bool(o, "metered") == true, WireJson.Long(o, "wifi"),
                WireJson.Long(o, "mobile")).ToString().ToLowerInvariant());
            break;
        case "older" when WireJson.Str(o, "than") is { } than:
            result = w => w.WriteBooleanValue(GroupRules.IsOlder(WireJson.Str(o, "app"), than));
            break;
        case "page_title" when B64u.Decode(WireJson.Str(o, "body")) is { } body:
            result = w => w.WriteStringValue(LinkTitles.PageTitle(body, WireJson.Str(o, "type")));
            break;
        case "page_picture" when B64u.Decode(WireJson.Str(o, "body")) is { } body && WireJson.Str(o, "page") is { } page:
            result = w => w.WriteStringValue(LinkTitles.PagePicture(body, WireJson.Str(o, "type"), page));
            break;
        case "picture_address" when WireJson.Str(o, "page") is { } page:
            result = w => w.WriteStringValue(LinkTitles.PictureAddress(text, page));
            break;
        case "legible":
            result = w => w.WriteStringValue(LinkTitles.Legible(text));
            break;
        case "clean_keywords":
            var words = Search.CleanKeywords(Texts(o, "words"));
            result = w => WriteList(w, words);
            break;
        case "find" when WireJson.Str(o, "word") is { } looked:
            result = w => w.WriteStringValue(Search.Find(looked, text));
            break;
        case "rank" when WireJson.Str(o, "query") is { } query:
            var rank = Search.Rank(query, Texts(o, "keywords"), Texts(o, "fields"));
            result = w => { if (rank is { } fits) w.WriteNumberValue(fits); else w.WriteNullValue(); };
            break;
        // Section 16 additions.
        case "kinds":
            result = w => WriteList(w, ItemKinds.Of(text).Select(ItemKinds.Name));
            break;
        case "pieces":
            result = w => WriteList(w, ItemKinds.Pieces(text));
            break;
        case "clean_autofolder" when WireJson.Prop(o, "rule") is { } given:
            var cleaned = AutoFolders.Read(given);
            result = w => { if (cleaned is null) w.WriteNullValue(); else WireJson.WriteFolderRule(w, cleaned with { Ts = 0 }); };
            break;
        case "autofolder_key" when WireJson.Prop(o, "rule") is { } given:
            result = w => w.WriteStringValue(AutoFolders.Read(given) is { } keyed ? AutoFolders.Key(keyed) : "");
            break;
        case "choose_autofolder" when WireJson.Prop(o, "item") is { } item:
            var chosen = AutoFolders.Choose(WireJson.Arr(o, "rules").Select(AutoFolders.Read).OfType<FolderRule>(),
                new SortedItem(Kinds(item), Texts(item, "texts"), WireJson.Str(item, "app"), WireJson.Str(item, "src")));
            result = w => w.WriteStringValue(chosen?.Id);
            break;
        case "terms" when WireJson.Str(o, "query") is { } query:
            result = w =>
            {
                w.WriteStartArray();
                foreach (var term in new SearchQuery(query, Day(o, "today"), Number("first")).Terms)
                {
                    w.WriteStartObject();
                    WriteTexts(w, "words", term.Words);
                    if (term.Kind is { } meant) w.WriteString("kind", ItemKinds.Name(meant));
                    if (term.Days is var (from, to)) { w.WriteString("from", $"{from:yyyy-MM-dd}"); w.WriteString("to", $"{to:yyyy-MM-dd}"); }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            };
            break;
        case "rank_item" when WireJson.Str(o, "query") is { } query && WireJson.Prop(o, "item") is { } item:
            var place = Search.Rank(query, Texts(item, "keywords"), Texts(item, "fields"), Kinds(item), Day(item, "day"), Day(o, "today"), Number("first"));
            result = w => { if (place is { } fits) w.WriteNumberValue(fits); else w.WriteNullValue(); };
            break;
        case "digests":
            var (all, digests) = HistoryDigest.Of(WireJson.Arr(o, "clips").Select(c => (WireJson.Str(c, "id") ?? "", WireJson.Long(c, "ts") ?? 0)));
            result = w =>
            {
                w.WriteStartObject();
                w.WriteString("all", all);
                WireJson.WriteDays(w, digests);
                w.WriteEndObject();
            };
            break;
        case "proof" when Hex.Decode(WireJson.Str(o, "private")) is { } scalar && B64u.Decode(WireJson.Str(o, "ephemeral")) is { } other && Hex.Decode(WireJson.Str(o, "transcript")) is { } transcript:
            using (var pair = new KeyPair(scalar))
            {
                var proof = pair.Proof(other, transcript);
                result = w => w.WriteStringValue(proof);
            }
            break;
        case "pairing_link" when WireJson.Str(o, "uri") is { } uri:
            result = w => w.WriteStringValue(PairingInvite.LinkTo(uri));
            break;
        case "read_pairing_link":
            var fields = PairingInvite.ReadLink(text);
            result = w =>
            {
                if (fields is null) { w.WriteNullValue(); return; }
                w.WriteStartObject();
                foreach (var (key, value) in fields) w.WriteString(key, value);
                w.WriteEndObject();
            };
            break;
        case "nearby" when Hex.Decode(WireJson.Str(o, "key")) is { } groupKey && WireJson.Long(o, "day") is { } utcDay && WireJson.Str(o, "device") is { } nearby:
            result = w =>
            {
                w.WriteStartObject();
                w.WriteString("service", NearbyNames.Service(groupKey, utcDay));
                w.WriteString("tag", NearbyNames.Tag(groupKey, utcDay, nearby));
                w.WriteEndObject();
            };
            break;
    }
    if (result is null) Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "vector needs fn and its arguments"); });
    else Emit(w => { w.WriteString("ev", "vector"); w.WritePropertyName("out"); result(w); });
}

static void WriteList(Utf8JsonWriter w, IEnumerable<string> texts)
{
    w.WriteStartArray();
    foreach (var text in texts) w.WriteStringValue(text);
    w.WriteEndArray();
}

static void Usage()
{
    Console.Error.WriteLine("usage: Nearclip.Cli --state <dir> --name <name> [--port <n>]");
    Environment.Exit(2);
}
