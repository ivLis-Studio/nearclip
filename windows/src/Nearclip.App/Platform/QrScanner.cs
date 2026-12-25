using ZXing;
using ZXing.Common;
using ZXing.Multi.QrCode;

namespace Nearclip.App.Platform;

/// <summary>Finds QR codes in a picture (DESIGN.md §9.8).</summary>
internal static class QrScanner
{
    static readonly Dictionary<DecodeHintType, object> Hints = new() { [DecodeHintType.TRY_HARDER] = true };

    /// <summary>What the largest code in the picture says; null when there is none.</summary>
    /// <param name="bgra">Top-down BGRA with straight alpha.</param>
    public static string? Read(byte[] bgra, int width, int height)
    {
        var picture = new RGBLuminanceSource(bgra, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
        // Dark mode shows codes in light on dark.
        return Largest(picture) ?? Largest(new InvertedLuminanceSource(picture));
    }

    static string? Largest(LuminanceSource picture) => new QRCodeMultiReader().decodeMultiple(new BinaryBitmap(new HybridBinarizer(picture)), Hints)?
        .Where(code => !string.IsNullOrEmpty(code.Text)).MaxBy(Size)?.Text;

    /// <summary>The distance of two corners of the code.</summary>
    static float Size(Result code) => code.ResultPoints is [{ } first, { } second, ..] ? ResultPoint.distance(first, second) : 0;
}
