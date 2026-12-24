using System.Text.Json;
using Nearclip.App.Platform;

namespace Nearclip.App.Model;

/// <summary>What another app gave to Nearclip in the share sheet (DESIGN.md §9.16): a text or link, a picture, or files. It waits in a folder
/// of its own until it is sent or the user closes the window.</summary>
/// <param name="Image">The name of a PNG or JPEG file in that folder.</param>
/// <param name="Files">Paths of files and folders.</param>
/// <param name="App">The app it comes from.</param>
internal sealed record SharedContent(string? Text = null, string? Html = null, string? Image = null, IReadOnlyList<string>? Files = null, string? App = null)
{
    static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    static string Root => AppModel.SharedFolder("Share");

    /// <summary>A name for a new folder. Only names like this one are opened and deleted, whatever a command line says.</summary>
    public static string NewId() => Guid.NewGuid().ToString("N");

    public static string FolderOf(string id) => Path.Combine(Root, id);

    static string FileOf(string id) => Path.Combine(FolderOf(id), "share.json");

    /// <summary>Whether it still waits to be sent.</summary>
    public static bool IsWaiting(string id) => File.Exists(FileOf(id));

    public void Save(string id) => File.WriteAllText(FileOf(id), JsonSerializer.Serialize(this, Options));

    public static SharedContent? Open(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;
        try { return JsonSerializer.Deserialize<SharedContent>(File.ReadAllText(FileOf(id)), Options); }
        catch (Exception e)
        {
            Log.Write("share: " + e.Message);
            return null;
        }
    }

    public static void Delete(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return;
        try
        {
            // First what says that it waits: the rest may still be in use.
            File.Delete(FileOf(id));
            Directory.Delete(FolderOf(id), true);
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) { Log.Write("share cleanup: " + e.Message); }
    }

    /// <summary>What was left behind when the PC was switched off.</summary>
    public static void DeleteOld()
    {
        try
        {
            var root = new DirectoryInfo(Root);
            if (!root.Exists) return;
            foreach (var folder in root.EnumerateDirectories())
                if (DateTime.UtcNow - folder.CreationTimeUtc > TimeSpan.FromDays(1)) Delete(folder.Name);
        }
        catch (Exception e) { Log.Write("share cleanup: " + e.Message); }
    }
}
