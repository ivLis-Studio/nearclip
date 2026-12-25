using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>What an item offers under the pointer: pinning and deleting it, and showing a sensitive text.</summary>
public sealed partial class ClipButtons : UserControl
{
    ClipItem? _item;

    static AppModel Model => AppHost.Current.Model;

    public ClipButtons()
    {
        InitializeComponent();
        Label(DeleteButton, "DeleteEverywhere");
    }

    static void Label(Button button, string text)
    {
        ToolTipService.SetToolTip(button, Loc.S(text));
        AutomationProperties.SetName(button, Loc.S(text));
    }

    public void Show(ClipItem item)
    {
        _item = item;
        PinButtonGlyph.Glyph = item.Pinned ? "\uE77A" : "\uE718";
        Label(PinButton, item.Pinned ? "Unpin" : "Pin");
        // No pin action for codes and sensitive text (PROTOCOL.md §12.4); sensitive items get Show / Hide instead.
        PinButton.Visibility = item.CanPin || item.Pinned ? Visibility.Visible : Visibility.Collapsed;
        var masked = Model.IsMasked(item);
        RevealButton.Visibility = item.IsSensitive ? Visibility.Visible : Visibility.Collapsed;
        RevealGlyph.Glyph = masked ? "\uE890" : "\uED1A";
        Label(RevealButton, masked ? "Show" : "Hide");
    }

    void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_item is { } item) Model.TogglePin(item);
    }

    void RevealButton_Click(object sender, RoutedEventArgs e)
    {
        if (_item is { } item) Model.ToggleReveal(item);
    }

    void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_item is { } item) Model.Delete(item);
    }
}
