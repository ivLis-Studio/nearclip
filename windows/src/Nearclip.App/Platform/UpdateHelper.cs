using System.Diagnostics;
using Nearclip.Core;

namespace Nearclip.App.Platform;

/// <summary>The last part of an update (DESIGN.md §12.3). Files that are in use cannot be replaced, so the new Nearclip.exe is started from the folder of the update. It waits until this
/// process has ended, puts the new files into their place, and starts Nearclip from there. When that does not come up, everything goes back, and the version that was there starts.</summary>
internal static class UpdateHelper
{
    /// <summary>What that process is started with, and what it starts Nearclip with.</summary>
    public const string Argument = "--replace", IsDone = "--updated", HasFailed = "--update-failed";

    static string SignalName => @"Local\" + Program.InstanceKey + ".update";

    /// <summary>Starts it. When this returns, it waits for this process to end.</summary>
    public static void Start(UpdateFolder folder)
    {
        if (!ComesUp(folder.Helper, Argument)) throw new InvalidOperationException("the new version does not start");
    }

    /// <summary>What it does.</summary>
    /// <returns>The exit code.</returns>
    public static int Work()
    {
        if (UpdateFolder.Around(AppContext.BaseDirectory) is not { } folder || !SayUp()) return 1;
        try
        {
            if (!Program.TryBecomePrimary(TimeSpan.FromSeconds(30))) throw new TimeoutException("Nearclip does not end");
            folder.Replace();
            // From here on Nearclip can run again.
            Program.Release();
            if (ComesUp(folder.App, "--relaunch", IsDone)) return 0;
        }
        catch (Exception e) { Log.Write("update: " + e.Message); }
        if (!folder.PutBack()) Log.Write("update: some of the old files are still in " + folder.App);
        Run(folder.App, "--relaunch", HasFailed).Dispose();
        return 1;
    }

    /// <summary>Starts the Nearclip in a folder, and waits until it says that it is there: one that has crashed can still be around for a while, and one that hangs is as well. Windows
    /// Security looks through every file that is new, so it has a minute.</summary>
    static bool ComesUp(string folder, params string[] arguments)
    {
        using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, SignalName);
        using var process = Run(folder, arguments);
        for (var tries = 0; tries < 600; tries++)
        {
            if (signal.WaitOne(100)) return true;
            if (!process.HasExited) continue;
            // Somebody has just started it, and it left the rest to that one.
            if (process.ExitCode == 0) return true;
            break;
        }
        process.Kill();
        process.WaitForExit();
        Log.Write($"update: the new version ended with {process.ExitCode:x}");
        return false;
    }

    /// <summary>Tells the process that has started this one that it is there. False: nobody waits for that.</summary>
    public static bool SayUp()
    {
        if (!EventWaitHandle.TryOpenExisting(SignalName, out var signal)) return false;
        using (signal) return signal.Set();
    }

    static Process Run(string folder, params string[] arguments) => Process.Start(new ProcessStartInfo(Path.Combine(folder, UpdateFolder.Exe), arguments) { UseShellExecute = false })!;
}
