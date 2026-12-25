using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Win32;

namespace Nearclip.App.Platform;

/// <summary>The icons of the apps on this PC, by the name that a clip carries (DESIGN.md §9.6, §10.4). Another device may have copied it: when the same app is
/// here, its icon shows too.</summary>
internal static class AppIcons
{
    const int Side = 48;

    static readonly Dictionary<string, ImageSource> s_icons = [];
    static Task<Dictionary<string, string>>? s_programs;
    static long s_lookedAt;

    /// <summary>Null: the app is not here, or has no icon.</summary>
    public static async Task<ImageSource?> OfAsync(string app)
    {
        if (s_icons.TryGetValue(app, out var known)) return known;
        // One that was started meanwhile is found a minute later.
        if (s_programs is null || Environment.TickCount64 - s_lookedAt > 60_000) (s_programs, s_lookedAt) = (Task.Run(Programs), Environment.TickCount64);
        if (!(await s_programs).TryGetValue(app, out var path) || await Task.Run(() => Pixels(path)) is not { } pixels) return null;
        var bitmap = new WriteableBitmap(Side, Side);
        using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels);
        return s_icons[app] = bitmap;
    }

    /// <summary>The programs whose names are known: those that something was copied from, those with a window, and those that tell Windows where they are.</summary>
    static Dictionary<string, string> Programs()
    {
        var paths = SourceApp.Seen.ToList();
        Native.EnumWindows((window, _) =>
        {
            if (Native.IsWindowVisible(window) && Native.ProcessPath(Native.ProcessOf(window)) is { } path) paths.Add(path);
            return true;
        }, IntPtr.Zero);
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var list = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
            foreach (var name in list?.GetSubKeyNames() ?? [])
            {
                using var entry = list!.OpenSubKey(name);
                if (entry?.GetValue("") is string path) paths.Add(path.Trim('"'));
            }
        }
        var programs = new Dictionary<string, string>();
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            if (File.Exists(path) && SourceApp.Name(path) is { } name) programs.TryAdd(name, path);
        return programs;
    }

    /// <summary>The first icon in the file of a program.</summary>
    static byte[]? Pixels(string path)
    {
        var icons = new IntPtr[1];
        if (Native.PrivateExtractIcons(path, 0, Side, Side, icons, IntPtr.Zero, 1, 0) is 0 or uint.MaxValue || icons[0] == IntPtr.Zero) return null;
        var screen = Native.GetDC(IntPtr.Zero);
        var parts = default(Native.ICONINFO);
        try
        {
            if (!Native.GetIconInfo(icons[0], out parts) || parts.hbmColor == IntPtr.Zero || Read(parts.hbmColor) is not { } pixels) return null;
            // An old icon has no transparency of its own, and a mask that is white where nothing is.
            var mask = Enumerable.Range(0, Side * Side).Any(i => pixels[i * 4 + 3] != 0) ? null : Read(parts.hbmMask);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (mask is not null) pixels[i + 3] = (byte)(255 - mask[i]);
                for (var c = i; c < i + 3; c++) pixels[c] = (byte)(pixels[c] * pixels[i + 3] / 255);
            }
            return pixels;
        }
        finally
        {
            Native.ReleaseDC(IntPtr.Zero, screen);
            Native.DeleteObject(parts.hbmColor);
            Native.DeleteObject(parts.hbmMask);
            Native.DestroyIcon(icons[0]);
        }

        // Top down, four bytes for each pixel.
        byte[]? Read(IntPtr bitmap)
        {
            var header = new Native.BITMAPINFOHEADER { biSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.BITMAPINFOHEADER>(), biWidth = Side, biHeight = -Side, biPlanes = 1, biBitCount = 32 };
            var bits = new byte[Side * Side * 4];
            return Native.GetDIBits(screen, bitmap, 0, Side, bits, ref header, 0) == Side ? bits : null;
        }
    }
}
