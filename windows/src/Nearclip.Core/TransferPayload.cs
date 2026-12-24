using System.Security.Cryptography;
using System.Text;

namespace Nearclip.Core;

/// <summary>One independently authenticated record per network chunk, including a short final record.</summary>
internal sealed class TransferPayload(string root, byte[] key)
{
    const int Nonce = 12, Tag = 16, Overhead = Nonce + Tag;
    const long Record = Wire.ChunkSize + Overhead;
    readonly object _migration = new();

    string SealedPath(string id) => Path.Combine(root, id + ".sealed");
    string LegacyPath(string id) => Path.Combine(root, id + ".data");

    public bool Exists(string id) => File.Exists(SealedPath(id)) || File.Exists(LegacyPath(id));

    /// <summary>The files here that belong to none of these ids, and what was being stored when the PC was switched off.</summary>
    public string[] Others(IReadOnlySet<string> ids) => Directory.EnumerateFiles(root).Where(path => Path.GetExtension(path) switch
    {
        ".sealed" or ".data" => !ids.Contains(Path.GetFileNameWithoutExtension(path)),
        ".part" => true,
        _ => false,
    }).ToArray();

    public void Delete(string id)
    {
        lock (_migration)
        {
            DeletePath(SealedPath(id));
            DeletePath(LegacyPath(id));
        }
    }

    /// <summary>Deletes a file nobody needs any more, if that is possible right now.</summary>
    internal static void DeletePath(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static byte[] Aad(string id, long index) => Encoding.UTF8.GetBytes(FormattableString.Invariant($"nearclip-transfer-v1:{id}:{index}"));

    byte[] Seal(ReadOnlySpan<byte> data, string id, long index)
    {
        var record = new byte[data.Length + Overhead];
        RandomNumberGenerator.Fill(record.AsSpan(0, Nonce));
        using var cipher = new AesGcm(key, Tag);
        cipher.Encrypt(record.AsSpan(0, Nonce), data, record.AsSpan(Nonce, data.Length),
            record.AsSpan(Nonce + data.Length), Aad(id, index));
        return record;
    }

    byte[] Open(byte[] record, string id, long index)
    {
        var data = new byte[record.Length - Overhead];
        using var cipher = new AesGcm(key, Tag);
        cipher.Decrypt(record.AsSpan(0, Nonce), record.AsSpan(Nonce, data.Length),
            record.AsSpan(Nonce + data.Length), data, Aad(id, index));
        return data;
    }

    static FileStream OpenRead(string path) =>
        File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    public (long Size, string Sha) Stage(Stream input, string id, long maximum) => SealStream(input, id, maximum, null);

    (long Size, string Sha) SealStream(Stream input, string id, long maximum, long? exact)
    {
        var temp = Path.Combine(root, Guid.NewGuid().ToString("D") + ".part");
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size = 0;
            var buffer = new byte[Wire.ChunkSize];
            using (var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write))
            {
                while (exact is null || size < exact.Value)
                {
                    var wanted = exact is null ? buffer.Length : (int)Math.Min(buffer.Length, exact.Value - size);
                    var count = input.ReadAtLeast(buffer.AsSpan(0, wanted), wanted, throwOnEndOfStream: exact is not null);
                    if (count == 0) break;
                    if (size + count > maximum) throw new IOException("Unsupported transfer size.");
                    hash.AppendData(buffer, 0, count);
                    output.Write(Seal(buffer.AsSpan(0, count), id, size / Wire.ChunkSize));
                    size += count;
                }
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, SealedPath(id));
            return (size, Hex.Encode(hash.GetHashAndReset()));
        }
        finally { DeletePath(temp); }
    }

    public void Migrate(FileTransfer item)
    {
        var id = item.StorageId;
        var old = LegacyPath(id);
        if (!File.Exists(old)) return;
        lock (_migration)
        {
            if (!File.Exists(old)) return;
            if (!File.Exists(SealedPath(id)))
            {
                using var input = OpenRead(old);
                if (input.Length > item.Size) throw new IOException("Transfer archive has excess data.");
                var length = input.Length == item.Size ? item.Size : input.Length / Wire.ChunkSize * Wire.ChunkSize;
                SealStream(input, id, item.Size, length);
            }
            File.Delete(old);
        }
    }

    public long Length(FileTransfer item, bool recover = false)
    {
        Migrate(item);
        var path = new FileInfo(SealedPath(item.StorageId));
        if (!path.Exists) return 0;
        var disk = path.Length;
        var whole = disk / Record * Wire.ChunkSize;
        var tail = item.Size - whole;
        var length = tail is > 0 and < Wire.ChunkSize && disk % Record == tail + Overhead ? item.Size : Math.Min(whole, item.Size);
        if (!recover || length == 0) return length;
        var index = (length - 1) / Wire.ChunkSize;
        try
        {
            using var input = OpenRead(path.FullName);
            Read(input, item.StorageId, index, length);
            return length;
        }
        catch (Exception e) when (e is IOException or CryptographicException)
        {
            return index * Wire.ChunkSize;
        }
    }

    byte[] Read(Stream input, string id, long index, long length)
    {
        var remaining = length - index * Wire.ChunkSize;
        if (remaining <= 0) throw new IOException("Transfer index is out of range.");
        input.Position = index * Record;
        var bytes = new byte[Math.Min(Wire.ChunkSize, remaining) + Overhead];
        input.ReadExactly(bytes);
        return Open(bytes, id, index);
    }

    public byte[] Read(FileTransfer item, long index)
    {
        Migrate(item);
        using var input = OpenRead(SealedPath(item.StorageId));
        return Read(input, item.StorageId, index, item.Size);
    }

    public void Append(FileTransfer item, long index, ReadOnlySpan<byte> data)
    {
        using var output = File.Open(SealedPath(item.StorageId), FileMode.OpenOrCreate, FileAccess.Write);
        var offset = index * Record;
        output.SetLength(offset);
        output.Position = offset;
        output.Write(Seal(data, item.StorageId, index));
    }

    public bool Verify(FileTransfer item)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        ReadChunks(item, data => hash.AppendData(data));
        return Hex.Encode(hash.GetHashAndReset()) == item.Sha;
    }

    public void Export(FileTransfer item, Stream output) => ReadChunks(item, data => output.Write(data));

    void ReadChunks(FileTransfer item, Action<byte[]> write)
    {
        Migrate(item);
        if (item.Size == 0) return;
        using var input = OpenRead(SealedPath(item.StorageId));
        long offset = 0;
        while (offset < item.Size)
        {
            var data = Read(input, item.StorageId, offset / Wire.ChunkSize, item.Size);
            write(data);
            offset += data.Length;
        }
    }
}
