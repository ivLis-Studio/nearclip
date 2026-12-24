using System.Buffers.Binary;

namespace Nearclip.Core;

/// <summary>Photos without the place they were taken (PROTOCOL.md §13.5; reference: spec/image_location.py, vectors:
/// spec/image-location-vectors.json). Only metadata changes: the picture data is copied as it is. Stray bytes are skipped, as
/// readers do, and a cut-off part ends the search; a location that was found before it is gone in any case.</summary>
public static class ImageLocation
{
    /// <summary>Entries that all cover a large block would take minutes. No camera writes that.</summary>
    const long MaxCleared = 1L << 29;

    static ReadOnlySpan<byte> JpegStart => [0xFF, 0xD8, 0xFF];
    static ReadOnlySpan<byte> PngStart => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    static ReadOnlySpan<byte> Exif => "Exif\0\0"u8;
    static ReadOnlySpan<byte> Xmp => "http://ns.adobe.com/xap/1.0/\0"u8;
    static ReadOnlySpan<byte> XmpExtension => "http://ns.adobe.com/xmp/extension/\0"u8;
    static ReadOnlySpan<byte> PngXmp => "XML:com.adobe.xmp\0"u8;
    static ReadOnlySpan<byte> Gps => "GPS"u8;

    /// <summary>The same JPEG or PNG without GPS metadata; <paramref name="data"/> itself when there is none, or when it is
    /// something else.</summary>
    public static byte[] Remove(byte[] data)
    {
        if (data.AsSpan().StartsWith(JpegStart)) return Jpeg(data) ?? data;
        if (data.AsSpan().StartsWith(PngStart)) return Png(data) ?? data;
        return data;
    }

    static byte[]? Jpeg(ReadOnlySpan<byte> d)
    {
        using var output = new MemoryStream(d.Length);
        output.Write(d[..2]);
        var i = 2;
        var changed = false;
        while (i + 4 <= d.Length)
        {
            var marker = d[i + 1];
            if (d[i] != 0xFF || marker == 0xFF) // stray or fill byte
            {
                output.WriteByte(d[i++]);
                continue;
            }
            if (marker is 0xDA or 0xD9) break; // the picture starts: everything from here stays as it is
            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                output.Write(d.Slice(i, 2));
                i += 2;
                continue;
            }
            var size = BinaryPrimitives.ReadUInt16BigEndian(d[(i + 2)..]);
            if (size < 2 || i + 2 + size > d.Length) break; // cut off
            var segment = d.Slice(i, 2 + size);
            var body = segment[4..];
            i += 2 + size;
            if (marker == 0xE1 && body.StartsWith(Exif))
            {
                var copy = segment.ToArray();
                if (!ClearGps(copy.AsSpan(4 + Exif.Length), out var cleared))
                {
                    changed = true;
                    continue;
                }
                changed |= cleared;
                output.Write(copy);
                continue;
            }
            if (marker == 0xE1 && (body.StartsWith(Xmp) || body.StartsWith(XmpExtension)) && body.IndexOf(Gps) >= 0)
            {
                changed = true;
                continue;
            }
            output.Write(segment);
        }
        if (!changed) return null;
        output.Write(d[i..]);
        return output.ToArray();
    }

    static byte[]? Png(ReadOnlySpan<byte> d)
    {
        using var output = new MemoryStream(d.Length);
        output.Write(d[..8]);
        var i = 8;
        var changed = false;
        while (i + 12 <= d.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(d[i..]);
            if (i + 12L + length > d.Length) break; // cut off
            var size = (int)length;
            var chunk = d.Slice(i, 12 + size);
            var kind = chunk.Slice(4, 4);
            var body = chunk.Slice(8, size);
            i += 12 + size;
            if (kind.SequenceEqual("eXIf"u8))
            {
                var copy = chunk.ToArray();
                if (!ClearGps(copy.AsSpan(8, size), out var cleared))
                {
                    changed = true;
                    continue;
                }
                if (cleared) BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(8 + size), Crc32(copy.AsSpan(4, 4 + size)));
                changed |= cleared;
                output.Write(copy);
                continue;
            }
            var compressed = body.Length > PngXmp.Length && body[PngXmp.Length] == 1;
            if ((kind.SequenceEqual("iTXt"u8) && body.StartsWith(PngXmp) && (body.IndexOf(Gps) >= 0 || compressed)) ||
                ((kind.SequenceEqual("tEXt"u8) || kind.SequenceEqual("zTXt"u8) || kind.SequenceEqual("iTXt"u8)) &&
                    (body.StartsWith("Raw profile type exif\0"u8) || body.StartsWith("Raw profile type APP1\0"u8) || body.StartsWith("Raw profile type xmp\0"u8))))
            {
                changed = true;
                continue;
            }
            output.Write(chunk);
        }
        if (!changed) return null;
        output.Write(d[i..]);
        return output.ToArray();
    }

    /// <summary>Empties the GPS directory of a TIFF block in place and zeroes its coordinates. False: the block cannot be
    /// parsed.</summary>
    static bool ClearGps(Span<byte> b, out bool cleared)
    {
        cleared = false;
        if (b.Length < 8) return false;
        var little = b[..2].SequenceEqual("II"u8);
        if (!little && !b[..2].SequenceEqual("MM"u8)) return false;
        if (U16(b, 2, little) != 42) return false;
        var ifd = U32(b, 4, little);
        var entries = U16(b, ifd, little);
        if (entries < 0) return false;
        long gps = -1;
        for (var i = 0; i < entries && gps < 0; i++)
        {
            var entry = ifd + 2 + 12L * i;
            var tag = U16(b, entry, little);
            var value = U32(b, entry + 8, little);
            if (tag < 0 || value < 0) return false;
            if (tag == 0x8825) gps = value;
        }
        if (gps < 0) return true;
        var count = U16(b, gps, little);
        if (count < 0 || gps + 2 + 12 * count > b.Length) return false;
        if (count == 0) return true;
        var total = 0L;
        for (var i = 0; i < count; i++)
        {
            var entry = gps + 2 + 12L * i;
            var size = TypeSize(U16(b, entry + 2, little)) * U32(b, entry + 4, little);
            if (size <= 4) continue;
            var at = U32(b, entry + 8, little);
            total += size;
            if (at + size > b.Length || total > MaxCleared) return false;
            b.Slice((int)at, (int)size).Clear();
        }
        b.Slice((int)gps, (int)(2 + 12 * count)).Clear();
        cleared = true;
        return true;
    }

    /// <summary>Bytes per value of a TIFF field type.</summary>
    static long TypeSize(long type) => type switch { 3 or 8 => 2, 4 or 9 or 11 => 4, 5 or 10 or 12 => 8, _ => 1 };

    /// <summary>−1 outside the block.</summary>
    static long U16(ReadOnlySpan<byte> b, long at, bool little)
    {
        if (at + 2 > b.Length) return -1;
        var v = b[(int)at..];
        return little ? BinaryPrimitives.ReadUInt16LittleEndian(v) : BinaryPrimitives.ReadUInt16BigEndian(v);
    }

    static long U32(ReadOnlySpan<byte> b, long at, bool little)
    {
        if (at + 4 > b.Length) return -1;
        var v = b[(int)at..];
        return little ? BinaryPrimitives.ReadUInt32LittleEndian(v) : BinaryPrimitives.ReadUInt32BigEndian(v);
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>The CRC of a PNG chunk.</summary>
    static uint Crc32(ReadOnlySpan<byte> data)
    {
        var c = uint.MaxValue;
        foreach (var x in data) c = CrcTable[(byte)(c ^ x)] ^ (c >> 8);
        return ~c;
    }
}
