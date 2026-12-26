using System.Collections;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Microsoft.UI.Xaml.Media.Imaging;
using QRCoder;

namespace Nearclip.App.Controls;

internal static class QrCode
{
    /// <summary>What the generator leaves white around a code, in modules.</summary>
    const int Quiet = 4;

    /// <summary>A pairing QR code: dark Iris modules on white, with error correction Q for the glyph in its centre (DESIGN.md §11.10). The edge that has to be white belongs to the
    /// tile it stands on, so that a camera sees larger modules.</summary>
    public static WriteableBitmap Render(string text, int targetPixels)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.Q);
        return Draw(data.ModuleMatrix, Quiet, targetPixels, 0x2B, 0x33, 0x8C);
    }

    /// <summary>Any text, black on white, for a phone's camera (DESIGN.md §8.1). A long text needs many modules: it gets less error
    /// correction, and the code grows beyond <paramref name="targetPixels"/> to keep them at <paramref name="modulePixels"/>, as far
    /// as <paramref name="maxPixels"/> allows.</summary>
    public static WriteableBitmap RenderText(string text, int targetPixels, int modulePixels, int maxPixels)
    {
        using var generator = new QRCodeGenerator();
        var level = Encoding.UTF8.GetByteCount(text) > 400 ? QRCodeGenerator.ECCLevel.L : QRCodeGenerator.ECCLevel.M;
        using var data = generator.CreateQrCode(text, level, forceUtf8: text.Any(c => c > '\x7f'));
        var matrix = data.ModuleMatrix;
        return Draw(matrix, 0, Math.Min(Math.Max(targetPixels, matrix.Count * modulePixels), maxPixels), 0, 0, 0);
    }

    /// <param name="without">So many modules at every side are left out.</param>
    static WriteableBitmap Draw(List<BitArray> matrix, int without, int targetPixels, byte r, byte g, byte b)
    {
        var count = matrix.Count - 2 * without;
        var module = Math.Max(2, targetPixels / count);
        var size = module * count;
        var px = new byte[size * size * 4];
        Array.Fill(px, (byte)255);
        for (var y = 0; y < count; y++)
        {
            var row = matrix[y + without];
            for (var x = 0; x < count; x++)
            {
                if (!row[x + without]) continue;
                for (var dy = 0; dy < module; dy++)
                {
                    var o = ((y * module + dy) * size + x * module) * 4;
                    for (var dx = 0; dx < module; dx++, o += 4)
                    {
                        px[o] = b; px[o + 1] = g; px[o + 2] = r; px[o + 3] = 255;
                    }
                }
            }
        }
        var bmp = new WriteableBitmap(size, size);
        using (var s = bmp.PixelBuffer.AsStream()) s.Write(px, 0, px.Length);
        bmp.Invalidate();
        return bmp;
    }
}
