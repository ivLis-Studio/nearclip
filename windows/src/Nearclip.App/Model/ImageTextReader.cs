using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Reads the text of images in the history, so that search finds them (PROTOCOL.md §13.4, DESIGN.md §8.6).</summary>
internal sealed class ImageTextReader(NearclipNode node) : ImageReader(node, "text in images")
{
    /// <summary>Without a recognizer nothing is stored: another device may be able to read the images.</summary>
    protected override bool IsAvailable => TextRecognition.IsAvailable;

    protected override IEnumerable<StoredClip> Unread(IReadOnlyList<StoredClip> newest)
    {
        var ids = newest.Select(c => c.Id).ToHashSet();
        return Node.ImagesWithoutText(Newest).Where(c => ids.Contains(c.Id));
    }

    protected override bool Read(StoredClip image)
    {
        // The same picture copied again has the same text.
        if (Node.Snapshot().History.FirstOrDefault(c => c.ImageText is not null && c.Clip.Sha == image.Clip.Sha)?.ImageText is { } known)
            return Node.StoreImageText(known, id: image.Id);
        if (Node.ReadBlob(image.Id) is not { } data) return false;
        var lines = TextRecognition.RecognizeAsync(data, MaxPixels).GetAwaiter().GetResult();
        return !IsAllowed || Node.StoreImageText(string.Join('\n', lines), id: image.Id);
    }
}
