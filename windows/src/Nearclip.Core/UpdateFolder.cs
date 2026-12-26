using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;

namespace Nearclip.Core;

/// <summary>What an update needs until it is in its place (DESIGN.md §12.3, PROTOCOL.md §17.2), in a folder beside the files of the app. That is on the same drive, so files only move while
/// Nearclip is off, and nothing has to be written then.</summary>
/// <param name="app">Where the app is.</param>
public sealed class UpdateFolder(string app)
{
    public const string Exe = "Nearclip.exe";
    const string Name = "Nearclip.update", HelperName = "helper";
    /// <summary>The files of a version, which the build writes down (Nearclip.App.csproj). Everything else beside them belongs to the user.</summary>
    const string List = "Nearclip.files.txt";
    /// <summary>Several times as much as the app has.</summary>
    const long MostBytes = 1 << 30;
    const int MostFiles = 5000;

    readonly string _path = Path.Combine(app, Name);
    readonly Stack<(string From, string To)> _moves = [];

    public string App => app;
    public string Zip => Path.Combine(_path, "Nearclip.zip");
    /// <summary>The files that are going to take the place of the old ones.</summary>
    string New => Path.Combine(_path, "new");
    string Old => Path.Combine(_path, "old");
    /// <summary>The same files once more. The process that moves the others runs from here.</summary>
    public string Helper => Path.Combine(_path, HelperName);

    /// <summary>For the process that runs from <see cref="Helper"/>. Null: it is somewhere else.</summary>
    public static UpdateFolder? Around(string helper)
    {
        var folder = Directory.GetParent(Path.TrimEndingDirectorySeparator(helper));
        return Path.GetFileName(Path.TrimEndingDirectorySeparator(helper)) == HelperName && folder is { Name: Name, Parent: { } parent } ? new(parent.FullName) : null;
    }

    /// <summary>Begins with an empty folder. False: Nearclip cannot write where it is.</summary>
    public bool Make()
    {
        if (!Delete()) throw new IOException("the last update is still in use");
        try { Directory.CreateDirectory(_path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        if (WholeFile.CanWrite(app)) return true;
        Delete();
        return false;
    }

    /// <summary>False: something of it is still in use.</summary>
    public bool Delete()
    {
        try
        {
            if (Directory.Exists(_path)) Directory.Delete(_path, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Whether there is room for the ZIP and twice what is in it, which is about three times as much.</summary>
    public bool HasRoomFor(long zip)
    {
        try { return new DriveInfo(_path).AvailableFreeSpace > 7 * zip; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return true; } // a folder in the network does not tell
    }

    // ------------------------------------------------------------------ what is in the ZIP

    /// <summary>Unpacks the ZIP, once it is clear that it is the one of the version. InvalidDataException: it is not, or something in it does not belong there.</summary>
    /// <param name="name">Its name on GitHub.</param>
    /// <param name="running">The version that is about to be replaced.</param>
    public void Unpack(AppRelease release, string name, byte[] sums, byte[] signature, Version running, string key = AppRelease.Key)
    {
        // Nobody can write into it any more.
        using var zip = File.OpenRead(Zip);
        if (!AppRelease.IsGenuine(SHA256.HashData(zip), name, sums, signature, key)) throw new InvalidDataException("not signed, or another file");
        Unpack(zip, New);
        // An old version is signed as well. It must not pass as a new one.
        if (!File.Exists(Path.Combine(New, Exe)) || VersionIn(New) != release.Version || release.Version <= running) throw new InvalidDataException("another version");
        Unpack(zip, Helper);
    }

    /// <summary>The version that the app in a folder says it is.</summary>
    static Version? VersionIn(string folder)
    {
        try { return AssemblyName.GetAssemblyName(Path.Combine(folder, "Nearclip.dll")).Version is { } v ? new(v.Major, v.Minor, v.Build) : null; }
        catch (Exception e) when (e is IOException or BadImageFormatException) { return null; }
    }

    /// <summary>Everything lands in the folder, which is new. All of it is looked at before the first file is written.</summary>
    internal static void Unpack(Stream zip, string folder)
    {
        zip.Position = 0;
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        var bytes = 0L;
        foreach (var entry in archive.Entries)
        {
            // Older versions of Compress-Archive write backslashes.
            var name = entry.FullName.Replace('\\', '/');
            // A file as Unix has them, or a folder, or nothing said about it. Anything else is a link or a device. On Windows a link has an attribute of its own.
            if ((entry.ExternalAttributes >> 16 & 0xF000) is not (0 or 0x4000 or 0x8000) || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("a link");
            var path = Inside(name.EndsWith('/') ? name[..^1] : name);
            if (name.EndsWith('/')) continue;
            if (!files.TryAdd(path, entry)) throw new InvalidDataException("a file that is there twice");
            // More than an entry says it has does not come out of it.
            if (files.Count > MostFiles || (bytes += entry.Length) > MostBytes) throw new InvalidDataException("too much");
        }
        foreach (var (path, entry) in files)
        {
            var to = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using var from = entry.Open();
            using var file = new FileStream(to, FileMode.CreateNew, FileAccess.Write);
            from.CopyTo(file);
        }
    }

    /// <summary>The path of a file below a folder. Whatever could lead out of there, onto another drive or to something that is no file has a name that Windows would not take.</summary>
    static string Inside(string name)
    {
        var parts = name.Split('/', '\\');
        return parts.All(part => part == WindowsFileName.Clean(part)) ? Path.Combine(parts) : throw new InvalidDataException("a path that leads elsewhere");
    }

    // ------------------------------------------------------------------ while Nearclip is off

    /// <summary>The old files go aside, and the new ones into their place. When anything fails everything goes back.</summary>
    public void Replace()
    {
        var fresh = FilesIn(New);
        var list = Path.Combine(app, List);
        // Somebody may have deleted the list. Then only what comes again is known to be from Nearclip.
        var old = File.Exists(list) ? File.ReadAllLines(list).Where(line => line.Length > 0).Select(Inside).ToList() : fresh;
        try
        {
            foreach (var file in old.Where(file => File.Exists(Path.Combine(app, file)))) Move(Path.Combine(app, file), Path.Combine(Old, file));
            foreach (var file in fresh) Move(Path.Combine(New, file), Path.Combine(app, file));
        }
        catch
        {
            PutBack();
            throw;
        }

        void Move(string from, string to)
        {
            MoveSoon(from, to);
            _moves.Push((from, to));
        }
    }

    /// <summary>The old files are where they were. False: not all of them.</summary>
    public bool PutBack()
    {
        var isWhole = true;
        while (_moves.TryPop(out var move))
            try { MoveSoon(move.To, move.From); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { isWhole = false; } // the others can still go
        return isWhole;
    }

    static List<string> FilesIn(string folder) => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file)).ToList();

    /// <summary>A virus scanner can have a file open for a moment, or the app that has only just ended.</summary>
    static void MoveSoon(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        for (var tries = 0; ; tries++)
            try
            {
                File.Move(from, to);
                return;
            }
            catch (Exception e) when (tries < 30 && e is IOException or UnauthorizedAccessException && File.Exists(from) && !Path.Exists(to)) { Thread.Sleep(100); }
    }
}
