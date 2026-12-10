// Headless Nearclip peer for cross-implementation tests (PROTOCOL.md §9).
//   Nearclip.Cli --state <dir> --name <name> [--port <n>] [--tailnet <dir> [--tailnet-control <url>]]
// One JSON event per line on stdout, one JSON command per line on stdin, free-form log on stderr.
using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Nearclip.Core;

string? stateDir = null;
var name = "Nearclip CLI";
var port = 0;
string? tailnetDir = null;
string? tailnetControl = null;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--state" when i + 1 < args.Length: stateDir = args[++i]; break;
        case "--name" when i + 1 < args.Length: name = args[++i]; break;
        case "--port" when i + 1 < args.Length: port = int.TryParse(args[++i], out var p) ? p : 0; break;
        case "--tailnet" when i + 1 < args.Length: tailnetDir = args[++i]; break;
        case "--tailnet-control" when i + 1 < args.Length: tailnetControl = args[++i]; break;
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

void WriteClip(Utf8JsonWriter w, Clip c, bool? live)
{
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
}

void WriteMembers(Utf8JsonWriter w, IEnumerable<MemberRecord> members)
{
    w.WriteStartArray("members");
    foreach (var m in members) WireJson.WriteMember(w, m);
    w.WriteEndArray();
}

NearclipNode node;
try
{
    node = new NearclipNode(new NearclipNode.Options
    {
        StateDirectory = Path.GetFullPath(stateDir!),
        DeviceName = name,
        Platform = "cli",
        AppVersion = "1.1.0",
        Model = "dotnet",
        Port = port,
        SecretStore = new FileSecretStore(Path.Combine(Path.GetFullPath(stateDir!), "secrets")),
        Tailnet = tailnetDir is null ? null : new TailnetOptions(Path.GetFullPath(tailnetDir), tailnetControl,
            Path.Combine(Path.GetFullPath(tailnetDir), "tailnet.log"), TestMode: tailnetControl is not null),
    });
}
catch (Exception e)
{
    Log("init failed: " + e);
    return 1;
}

void EmitTailnet(TailnetStatus st) => Emit(w =>
{
    w.WriteString("ev", "tailnet"); w.WriteString("state", st.State); w.WriteString("ip", st.Ip ?? ""); w.WriteNumber("peers", st.Peers.Count);
});
var lastTailnet = "";

node.Event += ev =>
{
    switch (ev)
    {
        case NodeEvent.Ready r:
            Emit(w => { w.WriteString("ev", "ready"); w.WriteString("id", node.DeviceId); w.WriteNumber("port", r.Port); w.WriteString("group", r.GroupId); w.WriteString("gt", r.GroupTag); });
            break;
        case NodeEvent.TicketCreated t:
            Emit(w => { w.WriteString("ev", "ticket"); w.WriteString("uri", t.Ticket.Uri); });
            break;
        case NodeEvent.PairCode c:
            Emit(w => { w.WriteString("ev", "pair_sas"); w.WriteString("sas", c.Code); });
            break;
        case NodeEvent.PairPromptShown p:
            Emit(w => { w.WriteString("ev", "pair_prompt"); w.WriteString("peer", p.Prompt.PeerId); w.WriteString("name", p.Prompt.Name); w.WriteString("sas", p.Prompt.Code); });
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
        case NodeEvent.ClipAdded { Local: false } a:
            Emit(w => { w.WriteString("ev", "clip"); w.WriteBoolean("apply", a.Apply); WriteClip(w, a.Clip.Clip, a.Live); });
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
            Emit(w => { w.WriteString("ev", "members"); WriteMembers(w, m.Members); });
            break;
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
            if (WireJson.Str(o, "text") is { } text) node.SendText(text, WireJson.Bool(o, "otp") == true, WireJson.Str(o, "peer"), WireJson.Bool(o, "receipt") == true);
            break;
        case "send_image":
        {
            var path = WireJson.Str(o, "path");
            byte[]? data = null;
            try { if (path is not null) data = File.ReadAllBytes(path); } catch (Exception) { }
            if (data is null) { Emit(w => { w.WriteString("ev", "error"); w.WriteString("msg", "cannot read image"); }); break; }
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
                    w.WriteBoolean("inLibrary", file.InLibrary); w.WriteBoolean("hidden", file.Hidden); w.WriteString("wait", file.WaitReason ?? "");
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
            if (WireJson.Str(o, "id") is { } did) node.Delete([did]);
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
                    WriteClip(w, c.Clip, null);
                    if (c.Delivered == true) w.WriteBoolean("delivered", true);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            });
            break;
        }
        case "members":
        {
            var snap = node.Snapshot();
            Emit(w => { w.WriteString("ev", "members"); WriteMembers(w, snap.Members); });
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

static void Usage()
{
    Console.Error.WriteLine("usage: Nearclip.Cli --state <dir> --name <name> [--port <n>]");
    Environment.Exit(2);
}
