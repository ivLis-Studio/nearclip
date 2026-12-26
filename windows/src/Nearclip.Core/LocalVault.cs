using System.Security.Cryptography;
using System.Text;

namespace Nearclip.Core;

internal sealed class LocalVault
{
    readonly byte[] _key;
    public LocalVault(ISecretStore secrets) {
        _key = secrets.Load("local-history-v1") ?? RandomNumberGenerator.GetBytes(32);
        if (_key.Length != 32) throw new CryptographicException("Invalid local history key");
        secrets.Save(_key, "local-history-v1");
    }
    internal byte[] TransferKey() => HMACSHA256.HashData(_key, "nearclip-transfer-v1"u8);

    /// <summary>A virus scanner or a backup program can have the file open for a moment.</summary>
    static byte[] ReadAll(string path) {
        for (var tries = 0; ; tries++) {
            try { return File.ReadAllBytes(path); }
            catch (IOException e) when (tries < 20 && e is not (FileNotFoundException or DirectoryNotFoundException)) { Thread.Sleep(50); }
        }
    }

    public byte[] Read(string path) {
        var data = ReadAll(path);
        if (data.AsSpan().StartsWith("NCV1"u8)) {
            if (data.Length < 32) throw new CryptographicException("Truncated history file");
            var plain = new byte[data.Length - 32];
            using var aes = new AesGcm(_key, 16);
            aes.Decrypt(data.AsSpan(4,12), data.AsSpan(16,plain.Length), data.AsSpan(data.Length-16), plain, Encoding.UTF8.GetBytes(Path.GetFileName(path)));
            return plain;
        }
        Write(path, data);
        return data;
    }
    /// <summary>Encrypts a file that an old version stored as it was. Of the others only the beginning is read, as there can be a thousand.</summary>
    public void Protect(string path) {
        try {
            using var file = File.OpenRead(path);
            Span<byte> start = stackalloc byte[4];
            if (file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.SequenceEqual("NCV1"u8)) return;
        }
        catch (IOException) { } // in use: reading it waits
        Read(path);
    }
    /// <param name="lasting">Returns when it is on the disk, so that it is whole also after a power cut.</param>
    public void Write(string path, byte[] plain, bool lasting = false) {
        var output = new byte[plain.Length + 32];
        "NCV1"u8.CopyTo(output);
        RandomNumberGenerator.Fill(output.AsSpan(4,12));
        using var aes = new AesGcm(_key, 16);
        aes.Encrypt(output.AsSpan(4,12), plain, output.AsSpan(16,plain.Length), output.AsSpan(output.Length-16), Encoding.UTF8.GetBytes(Path.GetFileName(path)));
        var tmp = path + ".vault.tmp";
        using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write)) {
            file.Write(output);
            file.Flush(flushToDisk: lasting);
        }
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, path, true);
    }
}
