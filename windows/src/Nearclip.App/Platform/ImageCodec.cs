using System.Buffers.Binary;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearclip.Core;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Nearclip.App.Platform;

/// <summary>PNG / JPEG / DIB conversions via Windows Imaging (WinRT BitmapEncoder/Decoder).</summary>
internal static class ImageCodec
{
    public static bool IsPng(ReadOnlySpan<byte> b) => b.Length > 24 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;
    public static bool IsJpeg(ReadOnlySpan<byte> b) => b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8;

    public static (int W, int H)? PngSize(ReadOnlySpan<byte> png) =>
        IsPng(png) ? ((int)BinaryPrimitives.ReadUInt32BigEndian(png[16..]), (int)BinaryPrimitives.ReadUInt32BigEndian(png[20..])) : null;

    /// <summary>Pixel size read from a PNG or JPEG file header, for received clips whose metadata has no w/h.</summary>
    public static (int W, int H)? SizeOfFile(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var buf = new byte[(int)Math.Min(fs.Length, 256 * 1024)];
            var n = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
            var b = buf.AsSpan(0, n);
            if (IsPng(b)) return PngSize(b);
            if (IsJpeg(b)) return JpegSize(b);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Width and height from the first SOFn segment.</summary>
    static (int W, int H)? JpegSize(ReadOnlySpan<byte> b)
    {
        var i = 2;
        while (i + 9 < b.Length)
        {
            if (b[i] != 0xFF) { i++; continue; }
            var marker = b[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }
            var length = (b[i + 2] << 8) | b[i + 3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
            i += 2 + length;
        }
        return null;
    }

    public static async Task<byte[]> EncodeAsync(byte[] bgra, int width, int height, bool jpeg, double quality = 0.9)
    {
        using var stream = new InMemoryRandomAccessStream();
        BitmapEncoder encoder;
        if (jpeg)
        {
            var props = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single) };
            encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, props);
        }
        else
        {
            encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        }
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, jpeg ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Straight,
            (uint)width, (uint)height, 96, 96, bgra);
        await encoder.FlushAsync();
        return await ReadAll(stream);
    }

    /// <param name="maxPixels">Larger pictures are scaled down to this width or height.</param>
    public static async Task<(byte[] Bgra, int W, int H)> DecodeAsync(byte[] data, uint maxPixels = uint.MaxValue)
    {
        using var stream = new InMemoryRandomAccessStream();
        return await PixelsAsync(await OpenAsync(data, stream), maxPixels, BitmapAlphaMode.Straight, ColorManagementMode.DoNotColorManage);
    }

    static async Task<(byte[] Bgra, int W, int H)> PixelsAsync(BitmapDecoder decoder, uint maxPixels, BitmapAlphaMode alpha, ColorManagementMode colors)
    {
        var scale = Math.Min(1, (double)maxPixels / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        uint Scaled(uint side) => scale < 1 ? (uint)Math.Max(1, Math.Floor(side * scale)) : side;
        var transform = new BitmapTransform();
        if (scale < 1)
        {
            transform.ScaledWidth = Scaled(decoder.PixelWidth);
            transform.ScaledHeight = Scaled(decoder.PixelHeight);
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, alpha, transform,
            ExifOrientationMode.RespectExifOrientation, colors);
        return (pixels.DetachPixelData(), (int)Scaled(decoder.OrientedPixelWidth), (int)Scaled(decoder.OrientedPixelHeight));
    }

    static async Task<BitmapDecoder> OpenAsync(byte[] data, InMemoryRandomAccessStream stream)
    {
        await stream.WriteAsync(data.AsBuffer());
        stream.Seek(0);
        return await BitmapDecoder.CreateAsync(stream);
    }

    /// <summary>The size of a picture the way it is held.</summary>
    public static async Task<(int W, int H)> SizeAsync(byte[] data)
    {
        using var stream = new InMemoryRandomAccessStream();
        var decoder = await OpenAsync(data, stream);
        return ((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
    }

    /// <summary>The longer side in pixels of the picture that is kept of a page (PROTOCOL.md §15.3).</summary>
    public const int PreviewSide = 640;
    const int MostPreviewBytes = 80_000, LeastSide = 64;
    const long MostPixels = 50_000_000;

    static bool IsGif(ReadOnlySpan<byte> b) => b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8);
    static bool IsWebP(ReadOnlySpan<byte> b) => b.Length > 12 && b.StartsWith("RIFF"u8) && b[8..].StartsWith("WEBP"u8);

    /// <summary>What is kept of a picture from the web: a small new JPEG on white, without anything that the file says about itself. Null when there
    /// is nothing to see in it, or too much.</summary>
    public static async Task<byte[]?> PreviewAsync(byte[] data)
    {
        if (!IsJpeg(data) && !IsPng(data) && !IsGif(data) && !IsWebP(data)) return null;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            var decoder = await OpenAsync(data, stream);
            if (Math.Min(decoder.PixelWidth, decoder.PixelHeight) < LeastSide || (long)decoder.PixelWidth * decoder.PixelHeight > MostPixels) return null;
            var (bgra, w, h) = await PixelsAsync(decoder, PreviewSide, BitmapAlphaMode.Premultiplied, ColorManagementMode.ColorManageToSRgb);
            for (var i = 0; i < bgra.Length; i += 4)
                for (var c = i; c < i + 3; c++) bgra[c] = (byte)Math.Min(255, bgra[c] + 255 - bgra[i + 3]);
            foreach (var quality in new[] { 0.8, 0.65, 0.5, 0.35 })
                if (await EncodeAsync(bgra, w, h, jpeg: true, quality) is { Length: <= MostPreviewBytes } jpeg) return jpeg;
        }
        catch (Exception e) { Log.Write("picture of a link: " + e.GetType().Name); }
        return null;
    }

    /// <summary>The largest bitmap that is drawn: what graphics cards take, and not more than 256 MB.</summary>
    const double MaxSide = 16384, MaxArea = 64e6;

    /// <summary>A picture to show, scaled down to this width in pixels.</summary>
    public static async Task<SoftwareBitmapSource> DrawAsync(byte[] data, int width)
    {
        using var stream = new InMemoryRandomAccessStream();
        var decoder = await OpenAsync(data, stream);
        double w = decoder.OrientedPixelWidth, h = decoder.OrientedPixelHeight;
        var scale = Math.Min(Math.Min(1, width / w), Math.Min(MaxSide / Math.Max(w, h), Math.Sqrt(MaxArea / (w * h))));
        var transform = new BitmapTransform();
        if (scale < 1)
        {
            transform.ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale));
            transform.ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var source = new SoftwareBitmapSource();
        await source.SetBitmapAsync(bitmap);
        return source;
    }

    static async Task<byte[]> ReadAll(IRandomAccessStream stream)
    {
        var bytes = new byte[stream.Size];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync((uint)stream.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }

    /// <summary>CF_DIB / CF_DIBV5 → top-down BGRA (<see cref="Dib.ToBgra"/>).</summary>
    public static (byte[] Bgra, int W, int H)? DibToBgra(byte[] dib) => Dib.ToBgra(dib);

    /// <summary>Straight-alpha BGRA → CF_DIBV5 (<see cref="Dib.FromBgra"/>).</summary>
    public static byte[] BgraToDibV5(byte[] bgra, int width, int height) => Dib.FromBgra(bgra, width, height);
}
