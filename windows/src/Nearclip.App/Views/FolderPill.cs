using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Windows.ApplicationModel.DataTransfer;

namespace Nearclip.App.Views;

/// <summary>A folder of pinned items in the row along the bottom of the screen (DESIGN.md §10.4). It shows them, and a card that is dropped on it is pinned
/// there.</summary>
internal sealed partial class FolderPill : Grid
{
    /// <summary>Around those that wait for a card.</summary>
    readonly Rectangle _outline = new()
    {
        RadiusX = 13, RadiusY = 13, StrokeThickness = 1.5, StrokeDashArray = [3, 2], IsHitTestVisible = false, Visibility = Visibility.Collapsed, Style = Themed.Style("DashedOutline"),
    };

    public RadioButton Button { get; }
    public string Folder { get; }
    /// <summary>A card that can be pinned is on its way.</summary>
    public bool IsWaiting { get; private set; }
    /// <summary>A card was dropped on it.</summary>
    public event Action? Dropped;

    /// <param name="group">The choices it is one of.</param>
    public FolderPill(string name, int count, string group)
    {
        Folder = name;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        content.Children.Add(new FontIcon { Glyph = "\uE8D5", FontSize = 12, FontFamily = (FontFamily)Application.Current.Resources["Icons"] });
        content.Children.Add(new TextBlock { Text = name, MaxWidth = 160 * WindowHelper.Growth, TextTrimming = TextTrimming.CharacterEllipsis });
        content.Children.Add(new TextBlock { Text = count.ToString(), FontSize = 11, VerticalAlignment = VerticalAlignment.Center });
        Button = new RadioButton { Content = content, GroupName = group, Style = Themed.Style("PillChoice") };
        AutomationProperties.SetName(Button, Loc.Plain(Loc.F("FolderA11y", name, count)));
        AutomationProperties.SetAutomationId(Button, "Folder");
        Button.ContextFlyout = ClipMenu.For(new FolderRow(name, count, IsOpen: true), withKeys: false);
        Children.Add(Button);
        Children.Add(_outline);
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            if (!IsWaiting) return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = name;
            e.Handled = true;
            ShowTarget(true);
        };
        DragLeave += (_, _) => ShowTarget(false);
        Drop += (_, e) =>
        {
            if (!IsWaiting) return;
            e.Handled = true;
            ShowTarget(false);
            Dropped?.Invoke();
        };
    }

    public void Wait(bool on)
    {
        IsWaiting = on;
        _outline.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowTarget(bool on) => Button.Style = Themed.Style(on ? "PillTarget" : "PillChoice");
}
