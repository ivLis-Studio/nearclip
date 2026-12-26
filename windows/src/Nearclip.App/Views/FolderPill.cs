using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace Nearclip.App.Views;

/// <summary>A folder of pinned items above the history (DESIGN.md §10.4, §12.1). It shows them, and an item that is dropped on it is pinned there.</summary>
internal sealed partial class FolderPill : Grid
{
    /// <summary>Around those that wait for an item.</summary>
    readonly Rectangle _outline = new()
    {
        RadiusX = 13, RadiusY = 13, StrokeThickness = 1.5, StrokeDashArray = [3, 2], IsHitTestVisible = false, Visibility = Visibility.Collapsed, Style = Themed.Style("DashedOutline"),
    };
    readonly TextBlock _count = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };

    public FolderButton Button { get; }
    public string Folder { get; }
    /// <summary>An item that can be pinned is on its way.</summary>
    public bool IsWaiting { get; private set; }
    /// <summary>An item was dropped on it.</summary>
    public event Action? Dropped;

    public FolderPill(string name, int count)
    {
        Folder = name;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        content.Children.Add(new FontIcon { Glyph = "\uE8D5", FontSize = 12, FontFamily = (FontFamily)Application.Current.Resources["Icons"] });
        content.Children.Add(new TextBlock { Text = name, MaxWidth = 160 * WindowHelper.Growth, TextTrimming = TextTrimming.CharacterEllipsis });
        content.Children.Add(_count);
        // Along the bottom of the screen the filters are choices of the same group.
        Button = new FolderButton { Content = content, GroupName = "kinds", Style = Themed.Style("PillChoice") };
        AutomationProperties.SetAutomationId(Button, "Folder");
        Button.ContextFlyout = ClipMenu.For(new FolderRow(name, count, IsOpen: true), withKeys: false);
        Count = count;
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

    /// <summary>How many items are in it.</summary>
    public int Count
    {
        set
        {
            _count.Text = value.ToString();
            AutomationProperties.SetName(Button, Loc.Plain(Loc.F("FolderA11y", Folder, value)));
        }
    }

    /// <summary>What is in it shows. Then it comes into view, with a little of those beside it.</summary>
    public bool IsChosen
    {
        set
        {
            Button.IsChecked = value;
            if (!value) return;
            if (IsLoaded) Come();
            else Loaded += (_, _) => { if (Button.IsChecked == true) Come(); };

            void Come() => StartBringIntoView(new BringIntoViewOptions { TargetRect = new Rect(-16, 0, ActualWidth + 32, ActualHeight) });
        }
    }

    public void Wait(bool on)
    {
        IsWaiting = on;
        _outline.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    void ShowTarget(bool on) => Button.Style = Themed.Style(on ? "PillTarget" : "PillChoice");
}

/// <summary>One of several choices, like any other radio button. But pressed again it ends that one.</summary>
internal sealed partial class FolderButton : RadioButton
{
    public event Action? Ended;

    protected override void OnToggle()
    {
        if (IsChecked == true) Ended?.Invoke();
        else base.OnToggle();
    }
}
