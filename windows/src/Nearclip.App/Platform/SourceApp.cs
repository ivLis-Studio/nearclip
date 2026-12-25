using System.Collections.Concurrent;
using System.Diagnostics;
using Nearclip.Core;

namespace Nearclip.App.Platform;

/// <summary>The app something was copied from (DESIGN.md §9.6), which "Ignore apps" looks at as well.</summary>
internal static class SourceApp
{
    /// <summary>Hosts the windows of other apps, so its name says nothing.</summary>
    const string FrameHost = "ApplicationFrameHost.exe";

    static readonly ConcurrentDictionary<string, string?> s_names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The programs whose names have been looked up.</summary>
    public static IEnumerable<string> Seen => s_names.Keys;

    /// <summary>The program whose window owns the clipboard, else the one in front.</summary>
    public static string? Path()
    {
        var owner = Native.GetClipboardOwner();
        var window = owner != IntPtr.Zero ? owner : Native.GetForegroundWindow();
        if (window == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(window, out var pid);
        return pid == 0 ? null : Native.ProcessPath(pid);
    }

    /// <summary>"Google Chrome": what the file of a program says it is, else the name of the file. Null for Nearclip itself, where parts
    /// of a text can be copied too.</summary>
    public static string? Name(string? path)
    {
        if (path is null) return null;
        if (s_names.TryGetValue(path, out var known)) return known;
        var file = System.IO.Path.GetFileName(path);
        string? name = null;
        if (!file.Equals(FrameHost, StringComparison.OrdinalIgnoreCase) && !path.Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
        {
            try { name = GroupRules.AppName(FileVersionInfo.GetVersionInfo(path).FileDescription); }
            catch (IOException) { }
            name ??= GroupRules.AppName(System.IO.Path.GetFileNameWithoutExtension(file));
        }
        return s_names[path] = name;
    }
}
