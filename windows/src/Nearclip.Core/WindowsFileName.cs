using System.Text;

namespace Nearclip.Core;

/// <summary>Names of files from other devices as Windows takes them (DESIGN.md §9.13, PROTOCOL.md §12.7). A Mac or a phone allows
/// characters and forms that Windows does not: "CON.txt" cannot be written at all, and "a.txt:b" would be a hidden stream of a.txt. The
/// same on every system, so that it can be tested anywhere.</summary>
public static class WindowsFileName
{
    /// <summary>The longest path that every program can open, and the longest name in a folder.</summary>
    const int MaxPath = 259, MaxName = 255;
    /// <summary>What a name gets at least, however deep the folder is.</summary>
    const int LeastName = 32;
    /// <summary>What is longer is a dot in a sentence rather than an extension.</summary>
    const int MaxExtension = 16;

    static readonly HashSet<string> Devices = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>The name with "_" for every character that Windows does not take, and without the dots and spaces it would drop at the
    /// end.</summary>
    public static string Clean(string name) => Named(name, "", MaxName);

    /// <summary>Where a file with this name goes in a folder. The name is shortened when the path gets too long, but not its
    /// extension.</summary>
    public static string PathIn(string folder, string name) => PathIn(folder, name, "");

    /// <summary>The same under a name that is free there: "Report.pdf", "Report (2).pdf" and so on.</summary>
    public static string FreePath(string folder, string name)
    {
        var path = PathIn(folder, name);
        for (var n = 2; Path.Exists(path); n++) path = PathIn(folder, name, $" ({n})");
        return path;
    }

    static string PathIn(string folder, string name, string number) =>
        Path.Combine(folder, Named(name, number, Math.Clamp(MaxPath - Path.Combine(folder, "_").Length + 1, LeastName, MaxName)));

    static string Named(string name, string number, int most)
    {
        var clean = new StringBuilder();
        foreach (var rune in name.EnumerateRunes()) // half of a surrogate pair comes as U+FFFD
            clean.Append(Rune.IsControl(rune) || rune == Rune.ReplacementChar || (rune.IsAscii && "<>:\"/\\|?*".Contains((char)rune.Value)) ? "_" : rune.ToString());
        name = clean.ToString().TrimEnd('.', ' ');
        if (name.Length == 0) name = "File";
        var extension = Path.GetExtension(name);
        if (extension.Length > MaxExtension || extension.Length == name.Length) extension = ""; // the second one: .gitignore
        var stem = name[..^extension.Length];
        var room = most - 1 - number.Length - extension.Length; // one for the "_" below
        if (stem.Length > room) stem = stem[..(char.IsHighSurrogate(stem[room - 1]) ? room - 1 : room)].TrimEnd('.', ' ');
        // A device goes by what stands before the first dot: NUL.tar.gz is NUL.
        if (Devices.Contains((stem + extension).Split('.')[0].TrimEnd(' '))) stem = "_" + stem;
        return stem + number + extension;
    }
}
