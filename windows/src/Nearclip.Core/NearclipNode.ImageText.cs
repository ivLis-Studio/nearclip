using System.Text;
using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>Text recognized in images, so that history search finds them (PROTOCOL.md §13.4).</summary>
public sealed partial class NearclipNode
{
    bool _readsImageText = true;

    /// <summary>"Search text in images" (default on). Off: this device forgets the results it has, ignores those of other
    /// devices and does not advertise <c>imgtext1</c> from the next session on.</summary>
    public void SetReadsImageText(bool on) => Q.Post(() =>
    {
        _readsImageText = on;
        if (on) return;
        foreach (var sc in _store.History.Where(c => c.ImageText is not null).ToList())
            if (_store.Replace(sc with { ImageText = null }) is { } cleared) Emit(new NodeEvent.ClipUpdated(cleared));
    });

    /// <summary>Images of the current group that are here and have not been read, newest first.</summary>
    public IReadOnlyList<StoredClip> ImagesWithoutText(int limit) => Q.Invoke(() => !_readsImageText ? [] : _store.History
        .Where(c => c.GroupId == GroupId && c.Clip.IsImage && c.ImageText is null && _store.HasBlob(c.Id)).Take(limit).ToList());

    /// <summary>Stores what was recognized in an image and tells the other devices. False: the image is gone or has a result
    /// already.</summary>
    public bool StoreImageText(string text, string id) => Q.Invoke(() =>
    {
        if (!_readsImageText || KeepImageText(Ids.Norm(id), text) is not { } updated) return false;
        foreach (var s in _online.Values.ToList()) SendImageText([updated], s);
        SortAgain(updated);
        return true;
    });

    StoredClip? KeepImageText(string id, string text)
    {
        // The first result stays, unless nothing was found: another device may read more languages.
        if (_store.Get(id) is not { ImageText: null or "", Clip.IsImage: true } sc || sc.GroupId != GroupId ||
            NormalizeImageText(text) is var result && result == sc.ImageText || _store.Replace(sc with { ImageText = result }) is not { } updated) return null;
        Emit(new NodeEvent.ClipUpdated(updated));
        return updated;
    }

    /// <summary>Lines joined with <c>\n</c>, at most 8,192 bytes. Empty when any of it is sensitive (§12.6), also a part that
    /// would be cut off.</summary>
    internal static string NormalizeImageText(string text)
    {
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        var cut = Utf8.Truncate(text, Wire.MaxImageText);
        return text.Split('\n').Concat(cut.Split('\n')).Append(cut).Any(part => SensitiveText.Detect(part) is not null) ? "" : cut;
    }

    /// <summary>The results among <paramref name="clips"/> that this peer may have.</summary>
    void SendImageText(IEnumerable<StoredClip> clips, PeerSession s)
    {
        if (!s.IsMember || !s.SupportsImageText) return;
        foreach (var items in clips.Where(c => c.ImageText is not null && MayShare(c, s))
                     .Select(c => (c.Id, c.ImageText!)).Chunk(Wire.MaxImageTextItems))
            s.SendJson(ImageText(items));
    }

    void HandleImageText(JsonElement o, PeerSession s)
    {
        if (!_readsImageText || !s.SupportsImageText || !IsRegistered(s)) return;
        var kept = new List<StoredClip>();
        foreach (var item in Arr(o, "items").Take(Wire.MaxImageTextItems))
            if (item.ValueKind == JsonValueKind.Object && Str(item, "text") is { } text && Encoding.UTF8.GetByteCount(text) <= Wire.MaxImageText &&
                KeepImageText(Ids.Norm(Str(item, "id")), text) is { } updated) kept.Add(updated);
        if (kept.Count == 0) return;
        foreach (var other in _online.Values.ToList())
            if (other != s) SendImageText(kept, other);
        foreach (var sc in kept) SortAgain(sc);
    }
}
