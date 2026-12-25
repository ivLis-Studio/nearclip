using Microsoft.UI.Xaml.Media.Imaging;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>The pictures of the history as they show in its windows, decoded once.</summary>
internal static class Thumbnails
{
    /// <summary>Those of rows, and those that fill a card, of which fewer are kept.</summary>
    static readonly Dictionary<(string Id, int Width), BitmapImage> Small = new(), Large = new();
    static readonly Dictionary<string, (int W, int H)> Sizes = new();

    static string PathOf(string id) => AppHost.Current.Node.BlobPath(id);

    /// <param name="width">Null: as wide as the picture is.</param>
    public static async Task<BitmapImage?> GetAsync(string id, int? width = 80)
    {
        var key = (id, width ?? 0);
        var (cache, most) = width <= 120 ? (Small, 300) : (Large, 40);
        if (cache.TryGetValue(key, out var cached)) return cached;
        try
        {
            using var file = File.OpenRead(PathOf(id));
            var picture = new BitmapImage();
            if (width is { } logical) (picture.DecodePixelWidth, picture.DecodePixelType) = (logical, DecodePixelType.Logical);
            await picture.SetSourceAsync(file.AsRandomAccessStream());
            if (cache.Count > most) cache.Clear();
            cache[key] = picture;
            return picture;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The size of a picture in pixels, from the beginning of its file. Null: it is not here yet, or cannot be read.</summary>
    public static (int W, int H)? SizeOf(string id)
    {
        if (Sizes.TryGetValue(id, out var known)) return known;
        if (ImageCodec.SizeOfFile(PathOf(id)) is not { } size) return null; // tried again the next time
        if (Sizes.Count > 1000) Sizes.Clear();
        return Sizes[id] = size;
    }

    /// <summary>The size of the picture of a link (DESIGN.md §10.3), and whether it fills a wide place. Smaller and higher ones are mostly logos. Null: there is none to
    /// show. Another device made it, so one that is much larger than ours is left alone.</summary>
    public static (int W, int H, bool IsWide)? OfLink(StoredClip sc) =>
        sc.HasLinkPicture && SizeOf(sc.Id) is var (w, h) && Math.Max(w, h) <= 4 * ImageCodec.PreviewSide ? (w, h, w >= 400 && w >= h * 1.2) : null;
}
