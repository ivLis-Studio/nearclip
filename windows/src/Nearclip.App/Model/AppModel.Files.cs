using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.Storage;

namespace Nearclip.App.Model;

/// <summary>Received files: where they go, and which ones are taken without asking (DESIGN.md §9.13, §9.14).</summary>
internal sealed partial class AppModel
{
    /// <summary>Received files cannot be saved to the folder of the user. New ones stay in Nearclip until that works again.</summary>
    public bool FilesFolderFails { get; private set; }

    /// <summary>What File Explorer calls the folder: "Downloads" has another name in other languages.</summary>
    string? _filesFolderName;

    public string FolderName(string path) =>
        path == Settings.FilesFolder && _filesFolderName is { } name ? name :
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } last ? last : path;

    /// <param name="folder">"": in Nearclip.</param>
    public void SetFilesFolder(string folder)
    {
        Settings.FilesFolder = folder;
        _filesFolderName = null;
        FilesFolderFails = false;
        SaveSettings();
        _ = CheckFilesFolderAsync();
    }

    /// <summary>Tries the folder out, so that the settings say what is wrong before a file arrives, and no longer when it is fine again.</summary>
    public async Task CheckFilesFolderAsync()
    {
        var folder = Settings.FilesFolder;
        if (folder.Length == 0) return;
        NoteFilesFolder(folder, await Task.Run(() => NearclipNode.CanSaveTo(folder)));
        if (!FilesFolderFails && _filesFolderName is null) await NameFilesFolderAsync();
    }

    async Task NameFilesFolderAsync()
    {
        var folder = Settings.FilesFolder;
        if (folder.Length == 0) return;
        string name;
        try { name = (await StorageFolder.GetFolderFromPathAsync(folder)).DisplayName; }
        catch (Exception e)
        {
            Log.Write("folder name unavailable: " + e.Message);
            return;
        }
        if (folder != Settings.FilesFolder || name.Length == 0) return;
        _filesFolderName = name;
        Raise(ModelChange.Settings);
    }

    void NoteFilesFolder(string folder, bool works)
    {
        if (folder != Settings.FilesFolder || FilesFolderFails == !works) return;
        FilesFolderFails = !works;
        Raise(ModelChange.Settings);
    }

    /// <summary>Puts a file that just arrived into the folder of the user. One that cannot be written there stays in Nearclip.</summary>
    async Task SaveToFolderAsync(FileTransfer file)
    {
        var folder = Settings.FilesFolder;
        if (folder.Length == 0) return;
        try
        {
            await Task.Run(() => _node.SaveReceivedFile(file.Id, folder));
            NoteFilesFolder(folder, works: true);
        }
        catch (Exception e)
        {
            Log.Write("received file: could not save it: " + e.Message);
            // It may also be the file: deleted meanwhile, or broken.
            if (e is IOException and not FileNotFoundException or UnauthorizedAccessException) NoteFilesFolder(folder, works: false);
        }
    }

    /// <summary>The largest sizes taken without asking; see <see cref="AppSettings.ReceiveWifi"/>.</summary>
    public void SetReceiveLimits(long? wifi, long? metered)
    {
        (Settings.ReceiveWifi, Settings.ReceiveMetered) = (wifi, metered);
        _node.SetAutoReceive(wifi, metered);
        SaveSettings();
    }
}
