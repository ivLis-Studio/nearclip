using System.Diagnostics;
using Microsoft.Windows.AppLifecycle;
using Nearclip.App.Model;
using Nearclip.Core;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.ShareTarget;
using Windows.Storage;

namespace Nearclip.App.Platform;

/// <summary>Nearclip in the share sheet of Windows (DESIGN.md §9.16, Microsoft Store edition). Windows starts a process of its own for
/// every share. That one only collects the content, has Nearclip show it, and tells Windows when the user is done with it, which brings
/// back the app the content comes from.</summary>
internal static class ShareTarget
{
    const int AnyProcess = -1; // ASFW_ANY

    /// <summary>Handles the share this process was started for. False: it was started for something else.</summary>
    /// <param name="instance">Title of the hidden window of a running Nearclip.</param>
    public static bool Run(string instance) =>
        // A share belongs to the kind of thread that asks for it. This one stays free to wait, the main thread has no message loop yet.
        PackageInfo.IsPackaged && Task.Run(() => RunAsync(instance)).GetAwaiter().GetResult();

    static async Task<bool> RunAsync(string instance)
    {
        ShareOperation share;
        try
        {
            if (AppInstance.GetCurrent().GetActivatedEventArgs() is not { Kind: ExtendedActivationKind.ShareTarget, Data: IShareTargetActivatedEventArgs activation }) return false;
            share = activation.ShareOperation;
        }
        catch (Exception e)
        {
            Log.Write("activation unavailable: " + e.Message);
            return false;
        }
        var id = SharedContent.NewId();
        try
        {
            Report(share.ReportStarted);
            var folder = Directory.CreateDirectory(SharedContent.FolderOf(id)).FullName;
            var content = await ReadAsync(share.Data, folder).WaitAsync(TimeSpan.FromMinutes(1));
            content.Save(id);
            // Files are read where they are when the user sends them. The other app has to keep them until then.
            if (content.Files is null) Report(share.ReportDataRetrieved);
            // The new process finds a running Nearclip, or becomes it. Whichever it is may come to the front.
            Native.AllowSetForegroundWindow(AnyProcess);
            using (Process.Start(new ProcessStartInfo(Startup.ExePath, "--share " + id) { UseShellExecute = false })) { }
            await WaitUntilDoneAsync(id, instance);
            Report(share.ReportCompleted);
        }
        catch (Exception e)
        {
            Log.Write("share: " + e);
            Report(() =>
            {
                Program.ApplyLanguage(AppSettings.Load(Program.SettingsPath).Language);
                share.ReportError(Loc.Raw("Files_Error"));
            });
        }
        finally { SharedContent.Delete(id); }
        return true;
    }

    /// <summary>Tells Windows how far the share is. It goes on when Windows does not want to know.</summary>
    static void Report(Action step)
    {
        try { step(); }
        catch (Exception e) { Log.Write("share: " + e.Message); }
    }

    /// <summary>Until the window for the share is closed, or Nearclip is gone. It may have to start first.</summary>
    static async Task WaitUntilDoneAsync(string id, string instance)
    {
        var start = Stopwatch.StartNew();
        while (SharedContent.IsWaiting(id) && (start.Elapsed < TimeSpan.FromSeconds(30) || Native.FindWindow(MessageWindow.ClassName, instance) != IntPtr.Zero))
            await Task.Delay(200);
    }

    static async Task<SharedContent> ReadAsync(DataPackageView data, string folder)
    {
        var app = data.Properties.ApplicationName;
        var items = data.Contains(StandardDataFormats.StorageItems) ? await data.GetStorageItemsAsync() : [];
        // A bitmap can also be the preview of a document, and an animation is more than its first frame.
        var original = items.Count == 1 ? items[0] as IStorageFile : null;
        if (data.Contains(StandardDataFormats.Bitmap) && (items.Count == 0 || (original?.ContentType is { } type && type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && type != "image/gif")))
            return new SharedContent(Image: await SavePictureAsync(data, original, folder), App: app);
        var files = new List<string>();
        foreach (var item in items)
        {
            if (item.Path.Length > 0) files.Add(item.Path);
            else if (item is IStorageFile file)
            {
                // One that only its app can read.
                var path = WindowsFileName.FreePath(folder, file.Name);
                await using var input = await file.OpenStreamForReadAsync();
                await using var output = File.Create(path);
                await input.CopyToAsync(output);
                files.Add(path);
            }
        }
        if (files.Count > 0) return new SharedContent(Files: files, App: app);
        if (data.Contains(StandardDataFormats.WebLink)) return new SharedContent(Text: (await data.GetWebLinkAsync()).AbsoluteUri, App: app);
        if (!data.Contains(StandardDataFormats.Text)) throw new InvalidDataException("nothing Nearclip can send");
        var html = data.Contains(StandardDataFormats.Html) ? CfHtml.Fragment(System.Text.Encoding.UTF8.GetBytes(await data.GetHtmlFormatAsync())) : null;
        return new SharedContent(Text: await data.GetTextAsync(), Html: html, App: app);
    }

    /// <summary>Puts a picture into the folder as PNG or JPEG and returns the name of the file. The file that comes with it is the original;
    /// the picture itself may be a copy in another format.</summary>
    static async Task<string> SavePictureAsync(DataPackageView data, IStorageFile? original, string folder)
    {
        var picture = original?.FileType.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" ? await ReadAllAsync(await original.OpenStreamForReadAsync()) : [];
        if (!ImageCodec.IsPng(picture) && !ImageCodec.IsJpeg(picture)) picture = await ReadAllAsync((await (await data.GetBitmapAsync()).OpenReadAsync()).AsStreamForRead());
        if (!ImageCodec.IsPng(picture) && !ImageCodec.IsJpeg(picture))
        {
            var (bgra, width, height) = await ImageCodec.DecodeAsync(picture);
            picture = await ImageCodec.EncodeAsync(bgra, width, height, jpeg: false);
        }
        var name = ImageCodec.IsJpeg(picture) ? "Nearclip.jpg" : "Nearclip.png";
        await File.WriteAllBytesAsync(Path.Combine(folder, name), picture);
        return name;
    }

    static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        await using (stream)
        {
            using var all = new MemoryStream();
            await stream.CopyToAsync(all);
            return all.ToArray();
        }
    }
}
