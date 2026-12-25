using System.Collections.Concurrent;
using System.Text.Json;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Looks for QR codes in the images of the history (DESIGN.md §9.8). What they say stays on this PC, encrypted for the user: it can
/// be the password of a Wi-Fi.</summary>
internal sealed class QrCodeReader : ImageReader
{
    const string Account = "qr-codes";

    readonly ISecretStore _store;
    /// <summary>What the code in a picture says, by the picture's SHA-256; empty: it has none.</summary>
    readonly ConcurrentDictionary<string, string> _codes = new();
    /// <summary>What was saved last.</summary>
    byte[]? _saved;

    /// <summary>A code was found. Raised on a background thread.</summary>
    public event Action? Found;

    public QrCodeReader(NearclipNode node, ISecretStore store) : base(node, "QR codes in images")
    {
        _store = store;
        try
        {
            if (store.Load(Account) is { } saved && JsonSerializer.Deserialize<Dictionary<string, string>>(saved) is { } codes)
                foreach (var (sha, content) in codes) _codes[sha] = content;
        }
        catch (Exception e) { Log.Write("QR codes: " + e.Message); } // the images are read again
    }

    public string? ContentOf(StoredClip image) => image.Clip.Sha is { } sha && _codes.TryGetValue(sha, out var content) && content.Length > 0 ? content : null;

    protected override IEnumerable<StoredClip> Unread(IReadOnlyList<StoredClip> newest) => newest.Where(c => c.Clip.Sha is { } sha && !_codes.ContainsKey(sha));

    protected override bool Read(StoredClip image)
    {
        if (Node.ReadBlob(image.Id) is not { } data) return false;
        var picture = ImageCodec.DecodeAsync(data, MaxPixels).GetAwaiter().GetResult();
        var content = QrScanner.Read(picture.Bgra, picture.W, picture.H) ?? "";
        _codes[image.Clip.Sha!] = content;
        if (content.Length > 0) Found?.Invoke();
        return true;
    }

    /// <summary>Saves the results, without those of pictures that are gone.</summary>
    protected override void Finished()
    {
        var pictures = Node.Snapshot().History.Select(c => c.Clip.Sha).ToHashSet();
        foreach (var sha in _codes.Keys.Where(sha => !pictures.Contains(sha))) _codes.TryRemove(sha, out _);
        var codes = new SortedDictionary<string, string>(_codes, StringComparer.Ordinal);
        var state = JsonSerializer.SerializeToUtf8Bytes(codes);
        if (_saved is { } saved && state.AsSpan().SequenceEqual(saved)) return;
        _store.Save(state, Account);
        _saved = state;
    }
}
