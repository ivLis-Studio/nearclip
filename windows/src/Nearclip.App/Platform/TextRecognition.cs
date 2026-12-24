using System.Runtime.InteropServices.WindowsRuntime;
using Nearclip.Core;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Nearclip.App.Platform;

/// <summary>Copy text (DESIGN.md §7.1) and search in images (§8.6): recognizes the text in an image on this PC with
/// Windows.Media.Ocr.</summary>
internal static class TextRecognition
{
    /// <summary>Whether Windows can read text in one of the user's languages.</summary>
    public static bool IsAvailable => OcrEngine.TryCreateFromUserProfileLanguages() is not null;

    /// <summary>The recognized lines (empty when there is no text or no recognizer for the user's languages).</summary>
    /// <param name="maxPixels">Larger images are scaled down to this width or height first.</param>
    public static async Task<IReadOnlyList<string>> RecognizeAsync(byte[] image, uint maxPixels = uint.MaxValue)
    {
        var engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null) return [];
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(image.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var transform = new BitmapTransform();
        // The recognizer takes images up to OcrEngine.MaxImageDimension on each side.
        var max = Math.Min(maxPixels, OcrEngine.MaxImageDimension);
        if (decoder.PixelWidth > max || decoder.PixelHeight > max)
        {
            var scale = Math.Min((double)max / decoder.PixelWidth, (double)max / decoder.PixelHeight);
            transform.ScaledWidth = (uint)Math.Max(1, Math.Floor(decoder.PixelWidth * scale));
            transform.ScaledHeight = (uint)Math.Max(1, Math.Floor(decoder.PixelHeight * scale));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var result = await engine.RecognizeAsync(bitmap);
        return result.Lines.Select(l => RecognizedText.Join(l.Words.Select(w => w.Text)).Trim()).Where(t => t.Length > 0).ToList();
    }
}
