using Nearclip.Core;

namespace Nearclip.App.Platform;

/// <summary>A copy in the list for pasting in order (DESIGN.md §9.1). It belongs to the list, whatever becomes of the history.</summary>
/// <param name="picture">The file of a picture, which may still be in the making.</param>
/// <param name="expiresAt">When sensitive text is over everywhere (PROTOCOL.md §12.6). The list does not keep it longer.</param>
internal sealed class QueuedClip(Clip clip, string key, Task<byte[]>? picture = null, long? expiresAt = null) : PasteItem(key)
{
    public Clip Clip { get; } = clip;
    public Task<byte[]>? Picture { get; } = picture;
    public bool IsOver => expiresAt <= Clock.NowMs();

    public override long Size => Picture is null ? 2L * ((Clip.Text?.Length ?? 0) + (Clip.Html?.Length ?? 0) + (Clip.Rtf?.Length ?? 0))
        : Picture.IsCompletedSuccessfully ? Picture.Result.Length : 4L * (Clip.W ?? 0) * (Clip.H ?? 0);
}

/// <summary>Hears of every copy on this PC while a list for pasting in order is open.</summary>
internal interface ICopyList
{
    void Add(QueuedClip item);
    /// <summary>Something was copied that does not go into the list.</summary>
    void LeaveOut(bool files);
    /// <summary>The clipboard is empty: a password manager took back what it had put there.</summary>
    void Emptied();
}
