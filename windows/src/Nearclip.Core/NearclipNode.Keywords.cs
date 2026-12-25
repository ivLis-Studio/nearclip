using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>What makes an item easy to find again: keywords (PROTOCOL.md §15.2) and pictures of links (§15.3).</summary>
public sealed partial class NearclipNode
{
    // ================================================================ keywords (§15.2)

    /// <summary>Gives clips these keywords on every device that has them, or takes theirs away with an empty list. A clip with keywords is one the
    /// user wants to keep, so it gets pinned.</summary>
    public void SetKeywords(IEnumerable<string> ids, IEnumerable<string> words)
    {
        var list = ids.Select(Ids.Norm).Distinct().ToList();
        var keywords = Search.CleanKeywords(words);
        Q.Post(() =>
        {
            var changed = new List<StoredClip>();
            foreach (var id in list)
            {
                if (_store.Get(id) is not { Clip.IsPinnable: true } sc || sc.Keywords.SequenceEqual(keywords)) continue;
                if (keywords.Length > 0 && !sc.Pinned) ChangePin(sc, true, keywords: keywords);
                else if (_store.Replace(sc with { Keywords = keywords, KeywordsTs = TimeOfChange(sc.KeywordsTs) }) is { } updated) changed.Add(updated);
            }
            KeywordsApplied(changed, null);
        });
    }

    /// <summary>Changes of keywords to every <c>keyword1</c> session that may receive the clip.</summary>
    void SendKeywords(IReadOnlyList<StoredClip> clips, PeerSession? except)
    {
        foreach (var s in _online.Values.ToList())
        {
            if (s == except || !s.IsMember || !s.SupportsKeywords) continue;
            foreach (var items in clips.Where(c => c.KeywordsTs > 0 && c.Clip.IsPinnable && MayShare(c, s)).Select(c => (c.Id, c.Keywords, c.KeywordsTs)).Chunk(Wire.MaxKeywordItems))
                s.SendJson(Keywords(items));
        }
    }

    static (string[] Words, long Ts)? ReadKeywords(JsonElement o) => ReadWords(o) is { } words && ChangeTime(o, "ts") is { } ts ? (words, ts) : null;

    void HandleKeywords(JsonElement o, PeerSession s)
    {
        if (!s.SupportsKeywords || !IsRegistered(s)) return;
        var changed = new List<StoredClip>();
        foreach (var item in Arr(o, "items").Take(PendingLimit))
            if (item.ValueKind == JsonValueKind.Object && Guid.TryParseExact(Str(item, "id"), "D", out var id) && ReadKeywords(item) is var (words, ts) &&
                ApplyKeywords(id.ToString("D"), words, ts) is { } updated) changed.Add(updated);
        KeywordsApplied(changed, s);
    }

    void KeywordsApplied(IReadOnlyList<StoredClip> changed, PeerSession? from)
    {
        if (changed.Count == 0) return;
        Emit(new NodeEvent.KeywordsChanged(changed));
        SendKeywords(changed, from);
    }

    /// <summary>Like a folder: the newer change, and of two at the same time the one with the greater key.</summary>
    internal static bool KeywordsWin(string[] words, long ts, string[] current, long currentTs) => FolderWins(Search.Key(words), ts, Search.Key(current), currentTs);

    /// <summary>Applies an item about keywords that wins. It changes no pin. Items for clips that are not here yet are remembered like pins
    /// (§12.4). Returns the changed clip.</summary>
    StoredClip? ApplyKeywords(string id, string[] words, long ts)
    {
        if (_store.Get(id) is not { } sc)
        {
            var pending = _store.State.PendingKeywords;
            if (_store.State.Tombstones.ContainsKey(id) || (pending.GetValueOrDefault(id) is { } known && !KeywordsWin(words, ts, known.Words, known.Ts))) return null;
            pending[id] = new PendingKeywords(words, ts, Now());
            KeepNewest(pending, p => p.At);
            return null;
        }
        if (sc.GroupId != GroupId || sc.LocalOnly || !sc.Clip.IsPinnable || !KeywordsWin(words, ts, sc.Keywords, sc.KeywordsTs)) return null;
        return _store.Replace(sc with { Keywords = words, KeywordsTs = ts });
    }

    // ================================================================ pictures of links (§15.3)

    /// <summary>Stores the picture of a link that this device read, a small JPEG, and tells the other devices. False: it is none, or the clip is
    /// gone, is no link or has one already.</summary>
    public bool SetLinkPicture(string id, byte[] jpeg) => Q.Invoke(() => KeepLinkPicture(Ids.Norm(id), jpeg, null));

    /// <summary>The page behind a link has no picture. Only this device remembers that, so that it does not open the page again.</summary>
    public void SetNoLinkPicture(string id) => Q.Post(() =>
    {
        if (_store.Get(Ids.Norm(id)) is { LinkPicture: null } sc && _store.Replace(sc with { LinkPicture = "" }) is { } updated) Emit(new NodeEvent.ClipUpdated(updated));
    });

    bool KeepLinkPicture(string id, byte[] jpeg, PeerSession? from)
    {
        if (jpeg.Length > Wire.MaxLinkPicture || !jpeg.AsSpan().StartsWith<byte>([0xFF, 0xD8, 0xFF]) ||
            _store.Get(id) is not { HasLinkPicture: false, Clip: { IsText: true, Text: { } text } } sc || sc.GroupId != GroupId || !GroupRules.IsLink(text) ||
            _store.KeepLinkPicture(sc, jpeg) is not { } updated) return false;
        Emit(new NodeEvent.LinkPictureStored(updated));
        foreach (var s in _online.Values.ToList())
            if (s != from) SendLinkPicture(updated, s);
        return true;
    }

    /// <summary>The picture of a link that has one, to a peer that may have it.</summary>
    void SendLinkPicture(StoredClip sc, PeerSession s)
    {
        if (sc.HasLinkPicture && s.IsMember && s.SupportsLinkPictures && MayShare(sc, s) && _store.ReadBlob(sc.Id) is { } jpeg) s.SendJson(LinkPicture(sc.Id, jpeg));
    }

    void HandleLinkPicture(JsonElement o, PeerSession s)
    {
        // More than this in base64 is too large anyway.
        if (s.SupportsLinkPictures && IsRegistered(s) && Str(o, "data") is { Length: <= 2 * Wire.MaxLinkPicture } data && B64u.Decode(data) is { } jpeg)
            KeepLinkPicture(Ids.Norm(Str(o, "id")), jpeg, s);
    }
}
