using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>What an item looks like in the history: a row or a card.</summary>
internal interface IClipView
{
    ClipItem? Item { get; }

    /// <summary>A device came, went or got another name.</summary>
    void ShowDevices();

    /// <summary>While items are being selected, a mark takes the place of the shortcut and the buttons.</summary>
    void ShowPick();

    /// <summary>The item is on the clipboard: it says so until the history closes (DESIGN.md §10.5).</summary>
    void ShowCopied(bool on);
}
