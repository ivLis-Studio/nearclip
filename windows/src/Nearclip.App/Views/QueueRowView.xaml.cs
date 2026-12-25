using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>A row on the card for pasting in order (DESIGN.md §9.1): done with a check mark, next in the accent color, later with its
/// number. A click makes it the next one.</summary>
public sealed partial class QueueRowView : UserControl
{
    readonly QueuedClip _item;
    bool _isNext, _over;

    /// <summary>The user chose this row, or wants it out of the list.</summary>
    public event Action? Chosen, Removed;

    internal PasteItem Item => _item;
    internal Button Button => Row;

    internal QueueRowView(QueuedClip item)
    {
        _item = item;
        InitializeComponent();
        AutomationProperties.SetAutomationControlType(Row, AutomationControlType.ListItem);
        AutomationProperties.SetName(RemoveButton, Loc.Plain(Loc.S("QueueRemove")));
        ToolTipService.SetToolTip(RemoveButton, Loc.S("QueueRemove"));
        if (item.Picture is { } picture) _ = LoadThumbnailAsync(picture);
    }

    /// <summary>What an item is, in one line. With App lock on nothing of it shows.</summary>
    internal static string TitleOf(QueuedClip item, bool locked)
    {
        var clip = item.Clip;
        if (locked) return "••••••••";
        if (clip.IsImage) return (clip.W ?? 0) > 0 ? Loc.F("Toast_ImageSize", clip.W!, clip.H ?? 0) : Loc.S("Kind_Image");
        if (clip.IsSensitive) return Format.SensitiveTitle(clip);
        return Format.Preview(clip.Text ?? "", 1) is { Length: > 0 } line ? line : "␣";
    }

    /// <param name="paused">Something else is on the clipboard, so the next paste does not take the next row.</param>
    internal void Show(int index, int count, bool isNext, bool paused, bool locked)
    {
        _isNext = isNext;
        var done = _item.IsDone;
        var onIris = isNext && !paused;
        var title = TitleOf(_item, locked);
        Title.Text = title;
        Title.FontWeight = isNext ? FontWeights.SemiBold : FontWeights.Normal;
        Title.Style = Themed.Style(onIris ? "TextOnIris" : done ? "TextTertiary" : "TextPrimary");
        NextFill.Visibility = onIris ? Visibility.Visible : Visibility.Collapsed;
        WaitingFill.Visibility = isNext && paused ? Visibility.Visible : Visibility.Collapsed;
        Mark.Visibility = isNext || done ? Visibility.Visible : Visibility.Collapsed;
        Mark.Glyph = isNext ? "\uF5B0" : "\uE73E";
        Mark.Style = Themed.Style(onIris ? "IconOnIris" : isNext ? "IconIris" : "IconOnline");
        Number.Visibility = isNext || done ? Visibility.Collapsed : Visibility.Visible;
        Number.Text = (index + 1).ToString();
        NextLabel.Style = Themed.Style(onIris ? "TextOnIris" : "TextSecondary");
        RemoveGlyph.Style = Themed.Style(onIris ? "IconOnIris" : "IconSecondary");
        ThumbTile.Visibility = _item.Clip.IsImage && !locked ? Visibility.Visible : Visibility.Collapsed;
        ThumbTile.Opacity = done ? 0.5 : 1;
        AutomationProperties.SetName(Row, Loc.Plain((isNext ? Loc.S("QueueNext") + ": " : done ? "✓ " : "") + title));
        AutomationProperties.SetPositionInSet(Row, index + 1);
        AutomationProperties.SetSizeOfSet(Row, count);
        ShowRemove();
    }

    /// <summary>The button is only there for the mouse. The Delete key does the same.</summary>
    void ShowRemove()
    {
        var remove = _over && !_item.IsDone;
        RemoveButton.Visibility = RemoveSpace.Visibility = remove ? Visibility.Visible : Visibility.Collapsed;
        NextLabel.Visibility = _isNext && !remove ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task LoadThumbnailAsync(Task<byte[]> picture)
    {
        try
        {
            using var stream = new MemoryStream(await picture);
            var thumbnail = new BitmapImage { DecodePixelHeight = 48, DecodePixelType = DecodePixelType.Logical };
            await thumbnail.SetSourceAsync(stream.AsRandomAccessStream());
            Thumb.Source = thumbnail;
        }
        catch (Exception) { /* The tile stays empty. The list drops what cannot be pasted. */ }
    }

    void Row_Click(object sender, RoutedEventArgs e) => Chosen?.Invoke();

    void Remove_Click(object sender, RoutedEventArgs e) => Removed?.Invoke();

    void Root_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _over = true;
        ShowRemove();
    }

    void Root_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _over = false;
        ShowRemove();
    }
}
