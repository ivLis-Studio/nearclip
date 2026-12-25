using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Looks through the images in the history in the background: one at a time, newest first, only the 200 newest, and not on
/// battery saver (DESIGN.md §8.6).</summary>
internal abstract class ImageReader(NearclipNode node, string name)
{
    protected const int Newest = 200;
    /// <summary>Larger pictures are scaled down for this, which is enough to read them and saves memory.</summary>
    protected const uint MaxPixels = 4096;

    readonly object _lock = new();
    /// <summary>Images that could not be read since Nearclip started.</summary>
    readonly HashSet<string> _unreadable = [];
    volatile bool _allowed;
    bool _running, _again;

    protected NearclipNode Node => node;
    protected bool IsAllowed => _allowed;

    /// <summary>Whether to read now.</summary>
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
        new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = name }.Start();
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
                if (!IsAvailable) continue;
                while (_allowed && Next() is { } next)
                {
                    if (!TryRead(next)) _unreadable.Add(next.Id);
                    Thread.Sleep(300);
                }
                Finished();
            }
            catch (Exception e) { Log.Write(name + ": " + e.Message); }
        }
    }

    StoredClip? Next()
    {
        var newest = node.Snapshot().History.Where(c => c.Clip.IsImage).Take(Newest).ToList();
        return Unread(newest).FirstOrDefault(c => !_unreadable.Contains(c.Id));
    }

    bool TryRead(StoredClip image)
    {
        try { return Read(image); }
        catch (Exception e)
        {
            Log.Write(name + ", one image: " + e.Message);
            return false;
        }
    }

    protected virtual bool IsAvailable => true;

    /// <summary>Those of the newest images that have no result yet, newest first.</summary>
    protected abstract IEnumerable<StoredClip> Unread(IReadOnlyList<StoredClip> newest);

    /// <summary>Reads one image and stores the result. False: it cannot be read.</summary>
    protected abstract bool Read(StoredClip image);

    /// <summary>Everything has been looked at for now.</summary>
    protected virtual void Finished() { }
}
