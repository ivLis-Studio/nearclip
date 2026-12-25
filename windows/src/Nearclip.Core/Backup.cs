using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nearclip.Core;

/// <summary>Why a backup cannot be read (PROTOCOL.md §14.7).</summary>
public enum BackupError
{
    /// <summary>The file is no backup.</summary>
    Format,
    /// <summary>A newer Nearclip made it.</summary>
    Version,
    /// <summary>The password does not open it.</summary>
    Password,
    /// <summary>It is cut off or was changed.</summary>
    Damaged,
}

public sealed class BackupException(BackupError error) : Exception("backup: " + error)
{
    public BackupError Error { get; } = error;
}

/// <summary>What is in a backup, and when and where it was made.</summary>
public sealed record BackupSummary(int Clips, int Pinned, int Images, long ImageBytes, long Created = 0, string? App = null, string? Platform = null);

/// <summary>What became of the items of a backup: new ones, ones that were here already, and ones that are not restored (codes, sensitive
/// text and what this version cannot use).</summary>
public sealed record RestoreResult(int Added, int Known, int Skipped);

/// <summary>An item of a backup. The picture of an image comes with it only while restoring.</summary>
internal sealed record BackupItem(Clip Clip, long At, ClipState State, string? Title, string? ImageText, string? SrcName, string? SrcPlatform, byte[]? Picture = null)
{
    /// <summary>Within the limits of a clip (PROTOCOL.md §6.1).</summary>
    public bool IsUsable => Clip.IsImage ? Clip is { Size: > 0 and <= Wire.MaxImage, Mime: "image/png" or "image/jpeg" }
        : Clip is { IsText: true, Text: { Length: > 0 } text } && Encoding.UTF8.GetByteCount(text) <= Wire.MaxText;
}

/// <summary>The parts of the file both sides share (PROTOCOL.md §14.7; reference: spec/backup.py, vectors: spec/backup-vectors.json).</summary>
internal static class BackupFormat
{
    public const byte Version = 1;
    public const int Iterations = 600_000;
    /// <summary>A file cannot keep a device busy for minutes.</summary>
    public const int MaxIterations = 5_000_000;
    public const int MaxHeader = 4096;
    public const int Tag = 16;
    /// <summary>Type byte, clip id and index of a piece of a picture.</summary>
    public const int ChunkHead = 1 + 36 + 4;
    public const string Kdf = "pbkdf2-sha256";

    public static ReadOnlySpan<byte> Magic => "NCBK"u8;

    public static AesGcm Cipher(string password, byte[] salt, int iterations) =>
        new(Rfc2898DeriveBytes.Pbkdf2(Utf8.Bytes(Utf8.Compose(password)), salt, iterations, HashAlgorithmName.SHA256, 32), Tag);
}

/// <summary>Reports progress in whole percent.</summary>
internal struct Percent(IProgress<double>? progress)
{
    int _last = -1;

    public void At(double fraction)
    {
        var percent = (int)(fraction * 100);
        if (progress is null || percent == _last) return;
        _last = percent;
        progress.Report(Math.Clamp(fraction, 0, 1));
    }
}

/// <summary>Writes a backup, one record after another.</summary>
internal sealed class BackupWriter : IDisposable
{
    readonly Stream _output;
    readonly byte[] _header;
    readonly AesGcm _aes;
    ulong _number;

    public BackupWriter(Stream output, string password)
    {
        _output = output;
        var salt = NcCrypto.Random(16);
        _header = WireJson.Object(w =>
        {
            w.WriteString("kdf", BackupFormat.Kdf);
            w.WriteNumber("iterations", BackupFormat.Iterations);
            w.WriteString("salt", B64u.Encode(salt));
        });
        _aes = BackupFormat.Cipher(password, salt, BackupFormat.Iterations);
        output.Write(BackupFormat.Magic);
        output.WriteByte(BackupFormat.Version);
        output.Write(Length(_header.Length));
        output.Write(_header);
    }

    static byte[] Length(int length)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)length);
        return bytes;
    }

    /// <summary>False when the message is too long for a record.</summary>
    public bool WriteJson(byte[] json)
    {
        if (json.Length + 1 + BackupFormat.Tag > Wire.MaxFrame) return false;
        Write([Wire.TypeJson, .. json]);
        return true;
    }

    public void WritePicture(string id, byte[] picture)
    {
        for (var offset = 0; offset < picture.Length; offset += Wire.ChunkSize)
        {
            var data = picture.AsSpan(offset, Math.Min(Wire.ChunkSize, picture.Length - offset));
            var record = new byte[BackupFormat.ChunkHead + data.Length];
            record[0] = Wire.TypeChunk;
            Encoding.ASCII.GetBytes(id, record.AsSpan(1, 36));
            BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(37, 4), (uint)(offset / Wire.ChunkSize));
            data.CopyTo(record.AsSpan(BackupFormat.ChunkHead));
            Write(record);
        }
    }

    void Write(byte[] record)
    {
        var output = new byte[record.Length + BackupFormat.Tag];
        _aes.Encrypt(NcCrypto.Nonce(_number++), record, output.AsSpan(0, record.Length), output.AsSpan(record.Length), _header);
        _output.Write(Length(output.Length));
        _output.Write(output);
    }

    public void Dispose() => _aes.Dispose();
}

/// <summary>A backup file that was read from its first to its last byte and is intact. Its pictures are not held in memory: restoring reads
/// the file once more, so it stays open until this is disposed.</summary>
public sealed class BackupFile : IDisposable
{
    readonly Stream _file;
    readonly byte[] _header;
    readonly AesGcm _aes;
    readonly long _records;

    public BackupSummary Summary { get; }

    internal BackupFile(Stream file, string password, IProgress<double>? progress, CancellationToken cancel)
    {
        _file = file;
        try
        {
            (_header, _aes) = Open(file, password);
            _records = file.Position;
            var summary = new BackupSummary(0, 0, 0, 0);
            foreach (var item in Read(pictures: false, manifest => summary = summary with
                     {
                         Created = Math.Clamp(WireJson.Long(manifest, "created") ?? 0, 0, DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()),
                         App = WireJson.Str(manifest, "app"), Platform = WireJson.Str(manifest, "platform"),
                     }, progress, cancel))
                summary = summary with
                {
                    Clips = summary.Clips + 1, Pinned = summary.Pinned + (item.State.Pin is { Pinned: true } ? 1 : 0),
                    Images = summary.Images + (item.Clip.IsImage ? 1 : 0), ImageBytes = summary.ImageBytes + (item.Clip.IsImage ? item.Clip.Size ?? 0 : 0),
                };
            Summary = summary;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static BackupException Damaged() => new(BackupError.Damaged);

    static (byte[] Header, AesGcm Aes) Open(Stream file, string password)
    {
        var (header, salt, iterations) = ReadHeader(file);
        return (header, BackupFormat.Cipher(password, salt, iterations));
    }

    /// <summary>What stands before the records, which needs no password.</summary>
    internal static (byte[] Header, byte[] Salt, int Iterations) ReadHeader(Stream file)
    {
        var start = new byte[9];
        if (file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length || !start.AsSpan().StartsWith(BackupFormat.Magic))
            throw new BackupException(BackupError.Format);
        if (start[4] != BackupFormat.Version) throw new BackupException(BackupError.Version);
        var length = BinaryPrimitives.ReadUInt32BigEndian(start.AsSpan(5));
        if (length is < 2 or > BackupFormat.MaxHeader) throw Damaged();
        var header = new byte[length];
        if (file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length) throw Damaged();
        using var info = Parse(header);
        if (WireJson.Str(info.RootElement, "kdf") != BackupFormat.Kdf || B64u.Decode(WireJson.Str(info.RootElement, "salt")) is not { Length: >= 8 and <= 64 } salt ||
            WireJson.Long(info.RootElement, "iterations") is not ({ } iterations and >= 1 and <= BackupFormat.MaxIterations)) throw Damaged();
        return (header, salt, (int)iterations);
    }

    static JsonDocument Parse(ReadOnlyMemory<byte> json)
    {
        // .NET would only notice when it reads the text.
        if (!System.Text.Unicode.Utf8.IsValid(json.Span)) throw Damaged();
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { throw Damaged(); }
    }

    /// <summary>The records of the file. The memory of one is used again for the next.</summary>
    IEnumerable<ReadOnlyMemory<byte>> Records()
    {
        _file.Position = _records;
        var length = new byte[4];
        byte[] closed = [], plain = [];
        for (ulong number = 0; _file.Position < _file.Length; number++)
        {
            var size = _file.ReadAtLeast(length, 4, throwOnEndOfStream: false) == 4 ? BinaryPrimitives.ReadUInt32BigEndian(length) : 0;
            if (size is <= BackupFormat.Tag or > Wire.MaxFrame || size > _file.Length - _file.Position) throw Damaged();
            var (all, text) = ((int)size, (int)size - BackupFormat.Tag);
            if (closed.Length < all) (closed, plain) = (new byte[all], new byte[all]);
            _file.ReadExactly(closed, 0, all);
            try { _aes.Decrypt(NcCrypto.Nonce(number), closed.AsSpan(0, text), closed.AsSpan(text, BackupFormat.Tag), plain.AsSpan(0, text), _header); }
            catch (CryptographicException) { throw new BackupException(number == 0 ? BackupError.Password : BackupError.Damaged); }
            yield return plain.AsMemory(0, text);
        }
    }

    /// <summary>The items of the file, each one after its picture was checked.</summary>
    /// <param name="pictures">Hands the pictures over too, one at a time.</param>
    internal IEnumerable<BackupItem> Read(bool pictures, Action<JsonElement>? manifest, IProgress<double>? progress, CancellationToken cancel)
    {
        var percent = new Percent(progress);
        var (started, ended, clips) = (false, false, 0L);
        BackupItem? image = null;
        byte[]? picture = null;
        var received = 0L;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var record in Records())
        {
            cancel.ThrowIfCancellationRequested();
            percent.At((double)_file.Position / _file.Length);
            if (ended) throw Damaged();
            if (record.Span[0] == Wire.TypeChunk)
            {
                if (image is null || record.Length <= BackupFormat.ChunkHead || Encoding.ASCII.GetString(record.Span[1..37]) != image.Clip.Id ||
                    BinaryPrimitives.ReadUInt32BigEndian(record.Span[37..41]) * (long)Wire.ChunkSize != received) throw Damaged();
                var data = record[BackupFormat.ChunkHead..];
                if (received + data.Length > image.Clip.Size) throw Damaged();
                hash.AppendData(data.Span);
                if (picture is not null) data.Span.CopyTo(picture.AsSpan((int)received));
                received += data.Length;
                if (received < image.Clip.Size) continue;
                if (Hex.Encode(hash.GetHashAndReset()) != image.Clip.Sha) throw Damaged();
                yield return image with { Picture = picture };
                image = null;
                continue;
            }
            if (record.Span[0] != Wire.TypeJson) continue;
            if (image is not null) throw Damaged();
            using var message = Parse(record[1..]);
            var o = message.RootElement;
            switch (WireJson.Str(o, "t"))
            {
                case "backup" when !started:
                    started = true;
                    manifest?.Invoke(o);
                    break;
                case "clip":
                    if (!started || ReadItem(o) is not { } item) throw Damaged();
                    clips++;
                    if (!item.Clip.IsImage)
                    {
                        yield return item;
                        break;
                    }
                    if (item.Clip.Size is not ({ } size and > 0)) throw Damaged();
                    image = item;
                    picture = pictures && item.IsUsable ? new byte[size] : null;
                    received = 0;
                    break;
                case "end":
                    if (!started || WireJson.Long(o, "clips") != clips) throw Damaged();
                    ended = true;
                    break;
            }
        }
        if (!ended || image is not null) throw Damaged();
    }

    static BackupItem? ReadItem(JsonElement o)
    {
        if (WireJson.ReadClip(WireJson.Prop(o, "clip") ?? default) is not { } clip) return null;
        return new BackupItem(clip, WireJson.Long(o, "at") ?? clip.Ts, NearclipNode.ReadState(o), WireJson.Str(o, "title"), WireJson.Str(o, "imageText"),
            WireJson.Str(o, "srcName"), WireJson.Str(o, "srcPlatform"));
    }

    public void Dispose()
    {
        _aes?.Dispose();
        _file.Dispose();
    }
}
