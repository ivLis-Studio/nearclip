using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>What can be done with several items at once, for as long as they are being selected (DESIGN.md §8.2).</summary>
public sealed partial class PickBar : UserControl
{
    HistoryWindow? _history;

    public PickBar()
    {
        InitializeComponent();
        PickQueue.SetWrappingText(Loc.S("QueueTitle"));
        PickCopy.SetWrappingText(Loc.S("CopyTogether"));
        foreach (var (button, text) in new[] { (PickFolder, "FolderMove"), (PickDelete, "DeleteEverywhere"), (PickCancel, "Cancel") })
        {
            AutomationProperties.SetName(button, Loc.S(text));
            ToolTipService.SetToolTip(button, Loc.S(text));
        }
    }

    internal void Attach(HistoryWindow history) => _history = history;

    /// <summary>All of it in one line.</summary>
    public bool IsWide
    {
        get => Grid.GetRow(Main) == 0;
        set
        {
            var columns = ((Grid)Content).ColumnDefinitions;
            (columns[0].Width, columns[1].Width) = value ? (GridLength.Auto, new GridLength(1, GridUnitType.Star)) : (new GridLength(1, GridUnitType.Star), GridLength.Auto);
            Grid.SetRow(Main, value ? 0 : 1);
            Grid.SetColumn(Main, value ? 1 : 0);
            Grid.SetColumnSpan(Main, value ? 1 : 5);
            Main.Margin = value ? new Thickness(6, 0, 6, 0) : new Thickness(0, 0, 8, 4);
        }
    }

    /// <param name="items">Those that are selected.</param>
    internal void Show(IReadOnlyList<ClipItem> items)
    {
        var count = Loc.F("SelectedCount", items.Count);
        if (PickCount.Text != count)
        {
            PickCount.Text = count;
            Narration.Say(PickCount, count);
        }
        PickCopy.IsEnabled = items.Any(i => i.Clip.Clip.IsText);
        PickDelete.IsEnabled = items.Count > 0;
        PickFolder.IsEnabled = items.Any(i => i.Pinned || i.CanPin);
        PickQueue.IsEnabled = items.Count is > 0 and <= PasteQueue.MaxItems;
    }

    void PickQueue_Click(object sender, RoutedEventArgs e) => _history?.QueuePicked();

    void PickCopy_Click(object sender, RoutedEventArgs e) => _history?.CopyPicked(other: Keyboard.IsDown(Windows.System.VirtualKey.Menu));

    void PickDelete_Click(object sender, RoutedEventArgs e) => _history?.DeletePicked();

    void PickCancel_Click(object sender, RoutedEventArgs e) => _history?.StopPicking();

    void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_history is null) return;
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.TopEdgeAlignedRight };
        foreach (var choice in ClipMenu.Folders(_history.Picked())) menu.Items.Add(choice);
        menu.ShowAt(PickFolder);
    }
}
