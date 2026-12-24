using System.Text;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>What other apps share with Nearclip (DESIGN.md §9.16).</summary>
internal sealed partial class AppModel
{
    /// <summary>Why a device cannot get it, as the name of a text; null: it can. A device that is away gets it later.</summary>
    public string? WhyNotTo(MemberRecord device, SharedContent content)
    {
        if (Repair.ContainsKey(device.Id)) return "Repair_Title";
        var policy = _node.PolicyFor(device.Id);
        if (!policy.Send || (content.Image is not null && !policy.Images)) return "Files_PolicyPause";
        return (content.Files is null ? _node.SupportsTargeting(device.Id) : _node.SupportsFiles(device.Id)) == false ? "Files_Update" : null;
    }

    /// <summary>Sends it without touching this PC's clipboard. To all devices, a text or picture goes like a new copy, so what each of them
    /// gets applies. To single ones it is sent by hand.</summary>
    /// <param name="folder">Where a picture is.</param>
    /// <param name="devices">Null: all.</param>
    /// <returns>What went wrong, as the name of a text; null: it is on its way.</returns>
    public async Task<string?> ShareAsync(SharedContent content, string folder, IReadOnlyList<string>? devices)
    {
        try
        {
            var everyone = devices ?? OtherMembers.Where(m => WhyNotTo(m, content) is null).Select(m => m.Id).ToList();
            if (content.Files is { } files) return await Task.Run(() => ShareFiles(files, everyone));
            if (content.Image is not { } image) return ShareText(content, devices);
            var data = await File.ReadAllBytesAsync(Path.Combine(folder, Path.GetFileName(image)));
            var mime = ImageCodec.IsJpeg(data) ? "image/jpeg" : "image/png";
            if (!Settings.SyncImages || data.Length > NearclipNode.AutomaticTransferLimit)
                return await Task.Run(() => QueueAll(everyone, device => _node.QueueImage(data, mime == "image/jpeg" ? "Nearclip.jpg" : "Nearclip.png", device)));
            var (width, height) = await ImageCodec.SizeAsync(data);
            return SendEach(devices, device => _node.SendImage(data, mime, width, height, recipient: device, requestReceipt: device is not null, app: AppOf(content)));
        }
        catch (Exception e)
        {
            Log.Write("share: " + e.Message);
            return "Files_Error";
        }
    }

    string? AppOf(SharedContent content) => Settings.SourceApps ? content.App : null;

    string? ShareText(SharedContent content, IReadOnlyList<string>? devices)
    {
        var text = content.Text ?? "";
        if (Encoding.UTF8.GetByteCount(text) > Wire.MaxText) return "TooLarge";
        var clean = Cleaned(text);
        return SendEach(devices, device => _node.SendText(clean ?? text, recipient: device, requestReceipt: device is not null, html: clean is null ? content.Html : null,
            detectSensitive: Settings.DetectSensitive, app: AppOf(content)));
    }

    string? SendEach(IReadOnlyList<string>? devices, Func<string?, StoredClip?> send)
    {
        var sent = devices is null ? [Sent(send(null))] : devices.Select(device => Sent(send(device))).ToList();
        return sent.Count > 0 && !sent.Contains(null) ? null : "Files_Error";
    }

    string? ShareFiles(IReadOnlyList<string> paths, IReadOnlyList<string> devices)
    {
        var temp = Path.Combine(Path.GetTempPath(), "Nearclip", "Outgoing", Guid.NewGuid().ToString("N"));
        var queued = new List<string>();
        try
        {
            foreach (var path in paths)
            {
                var (file, name) = Directory.Exists(path) ? Zip(path, temp) : (path, Path.GetFileName(path));
                queued.AddRange(_node.QueueFile(file, devices, name));
            }
            return null;
        }
        catch (Exception e)
        {
            Log.Write("share: " + e.Message);
            // All of them or none: the user is going to try again.
            foreach (var id in queued) _node.CancelFile(id);
            return "Files_Error";
        }
        finally { DeleteFolder(temp); }
    }

    static string? QueueAll(IReadOnlyList<string> devices, Func<string, string> queue)
    {
        foreach (var device in devices) queue(device);
        return devices.Count > 0 ? null : "Files_Error";
    }
}
