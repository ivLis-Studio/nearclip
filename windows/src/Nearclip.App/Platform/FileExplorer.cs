using System.Diagnostics;

namespace Nearclip.App.Platform;

/// <summary>Shows folders and files of the user in File Explorer.</summary>
internal static class FileExplorer
{
    public static void Open(string folder) => Start(() => new ProcessStartInfo(folder) { UseShellExecute = true });

    /// <summary>Selects a file in its folder. One that was moved or renamed meanwhile still shows the folder.</summary>
    public static void Show(string file) => Start(() => File.Exists(file)
        ? new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"")
        : new ProcessStartInfo(Path.GetDirectoryName(file)!) { UseShellExecute = true });

    /// <summary>A folder in the network can take its time.</summary>
    static void Start(Func<ProcessStartInfo> what) => Task.Run(() =>
    {
        try { Process.Start(what())?.Dispose(); }
        catch (Exception e) { Log.Write("file explorer: " + e.Message); }
    });
}
