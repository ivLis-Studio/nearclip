namespace Nearclip.Core;

/// <summary>Files for the user that get their name when they are complete and on the disk. Until then they stand next to it under another
/// one, so that half of a file never looks like a whole one.</summary>
internal static class WholeFile
{
    const string Suffix = ".nearclip-part";

    /// <summary>Writes a file under a name that Windows takes and that is free, such as "Report (2).pdf". Another file is never
    /// replaced.</summary>
    /// <returns>Where it is.</returns>
    public static string Add(string folder, string name, Action<Stream> write) => Write(folder, write, partial =>
    {
        while (true)
        {
            var path = WindowsFileName.FreePath(folder, name);
            try { File.Move(partial, path); }
            catch (IOException) when (Path.Exists(path)) { continue; } // somebody took the name just now
            return path;
        }
    });

    /// <summary>Writes a file in place of the one that has this path now.</summary>
    public static void Replace(string path, Action<Stream> write) => Write(Path.GetDirectoryName(Path.GetFullPath(path))!, write, partial =>
    {
        File.Move(partial, path, overwrite: true);
        return path;
    });

    static string Write(string folder, Action<Stream> write, Func<string, string> place)
    {
        // Left behind when the PC was switched off in the middle of one.
        foreach (var old in Directory.EnumerateFiles(folder, "*" + Suffix))
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(old) > TimeSpan.FromDays(1)) TransferPayload.DeletePath(old);
        var partial = Path.Combine(folder, Guid.NewGuid().ToString("N") + Suffix);
        try
        {
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
            {
                write(output);
                output.Flush(flushToDisk: true);
            }
            return place(partial);
        }
        finally { TransferPayload.DeletePath(partial); }
    }

    public static bool CanWrite(string folder)
    {
        try
        {
            using var probe = new FileStream(Path.Combine(folder, Guid.NewGuid().ToString("N") + Suffix), FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 1, FileOptions.DeleteOnClose);
            probe.Write(new byte[Wire.ChunkSize]);
            probe.Flush(flushToDisk: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
