using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Reads the text of images in the history in the background, so that search finds them (PROTOCOL.md §13.4,
/// DESIGN.md §8.6): one at a time, newest first, only the 200 newest.</summary>
internal sealed class ImageTextReader(NearclipNode node)
{
    const int Newest = 200;
    /// <summary>Larger pictures are scaled down for this, which is enough for text and saves memory.</summary>
    const uint MaxPixels = 4096;

    readonly object _lock = new();
    /// <summary>Images that could not be read since Nearclip started.</summary>
    readonly HashSet<string> _unreadable = [];
    volatile bool _allowed;
    bool _running, _again;

    /// <summary>Whether to read now: not with the setting off or on battery saver.</summary>
    public void Allow(bool allowed)
    {
        if (allowed == _allowed) return;
        _allowed = allowed;
        Wake();
    }

    /// <summary>There may be something new to read.</summary>
    public void Wake()
    {
        lock (_lock)
        {
            if (!_allowed) return;
            _again = true;
            if (_running) return;
            _running = true;
        }
        new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Text in images" }.Start();
    }

    void Run()
    {
        while (true)
        {
            lock (_lock)
            {
                if (!_again || !_allowed)
                {
                    _running = false;
                    return;
                }
                _again = false;
            }
            // Sending and showing a new image comes first.
            Thread.Sleep(2000);
            try
            {
                // Without a recognizer nothing is stored: another device may be able to read the images.
                if (!TextRecognition.IsAvailable) continue;
                while (_allowed && Next() is { } next)
                {
                    if (!Read(next)) _unreadable.Add(next.Id);
                    Thread.Sleep(300);
                }
            }
            catch (Exception e) { Log.Write("text in images: " + e.Message); }
        }
    }

    StoredClip? Next()
    {
        var newest = node.Snapshot().History.Where(c => c.Clip.IsImage).Take(Newest).Select(c => c.Id).ToHashSet();
        return node.ImagesWithoutText(Newest).FirstOrDefault(c => newest.Contains(c.Id) && !_unreadable.Contains(c.Id));
    }

    bool Read(StoredClip image)
    {
        // The same picture copied again has the same text.
        if (node.Snapshot().History.FirstOrDefault(c => c.ImageText is not null && c.Clip.Sha == image.Clip.Sha)?.ImageText is { } known)
            return node.StoreImageText(known, id: image.Id);
        try
        {
            if (node.ReadBlob(image.Id) is not { } data) return false;
            var lines = TextRecognition.RecognizeAsync(data, MaxPixels).GetAwaiter().GetResult();
            return !_allowed || node.StoreImageText(string.Join('\n', lines), id: image.Id);
        }
        catch (Exception e)
        {
            Log.Write("text in an image: " + e.Message);
            return false;
        }
    }
}
