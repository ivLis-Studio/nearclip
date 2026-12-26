using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.Windows.Storage.Pickers;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;

namespace Nearclip.App.Views;

/// <summary>Received files on the page about sending and receiving: where they go, and which ones come without asking (DESIGN.md §9.13, §9.14).</summary>
internal sealed partial class SettingsPages
{
    SettingsCard? _folderCard;
    DropDownButton? _folder;
    Button? _openFolder;

    void AddFolder(StackPanel p)
    {
        _openFolder = new Button { Style = St("SubtleIconButton"), Content = new FontIcon { Glyph = "\uE838", FontSize = 16 } };
        AutomationProperties.SetName(_openFolder, Loc.Raw("FilesFolderOpen"));
        ToolTipService.SetToolTip(_openFolder, Loc.S("FilesFolderOpen"));
        _openFolder.Click += (_, _) => FileExplorer.Open(S.FilesFolder);
        // Like the boxes for the sizes above.
        _folder = new DropDownButton { MinWidth = 180, MaxWidth = 280, HorizontalContentAlignment = HorizontalAlignment.Left };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        content.Children.Add(_openFolder);
        content.Children.Add(_folder);
        _folderCard = Add(p, SettingsItem.FilesFolder, content);
        RefreshFolder();
        _ = Model.CheckFilesFolderAsync();
    }

    void RefreshFolder()
    {
        if (_folderCard is null || _folder is null || _openFolder is null) return;
        var folder = S.FilesFolder;
        var name = folder.Length == 0 ? Loc.S("FilesFolderApp") : Model.FolderName(folder);
        _folder.Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTipService.SetToolTip(_folder, folder.Length == 0 ? null : folder);
        _openFolder.Visibility = folder.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _folderCard.Description = Model.FilesFolderFails ? Loc.F("FilesFolderMissing", name) : SettingsItem.FilesFolder.Detail;
        _folderCard.GlyphStyle = Model.FilesFolderFails ? St("IconWarning") : null;
        AutomationProperties.SetName(_folder, Loc.Plain(SettingsItem.FilesFolder.Title + ", " + name + (Model.FilesFolderFails ? ", " + _folderCard.Description : "")));

        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        var app = new RadioMenuFlyoutItem { Text = Loc.S("FilesFolderApp"), GroupName = "folder", IsChecked = folder.Length == 0 };
        app.Click += (_, _) => Model.SetFilesFolder("");
        menu.Items.Add(app);
        if (folder.Length > 0) menu.Items.Add(new RadioMenuFlyoutItem { Text = name, GroupName = "folder", IsChecked = true });
        menu.Items.Add(new MenuFlyoutSeparator());
        var choose = new MenuFlyoutItem { Text = Loc.S("FilesFolderChoose"), Icon = new FontIcon { Glyph = "\uE8DA" } };
        choose.Click += async (_, _) =>
        {
            var picker = new FolderPicker(_window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.Downloads };
            if (await picker.PickSingleFolderAsync() is { Path: { Length: > 0 } path }) Model.SetFilesFolder(path);
        };
        menu.Items.Add(choose);
        _folder.Flyout = menu;
    }

    void AddReceiveLimits(StackPanel p)
    {
        p.Children.Add(Section(Loc.S("ReceiveAuto")));
        const long mb = 1_000_000;
        (long? Bytes, string Text)[] sizes = [(10 * mb, Loc.F("ReceiveUpTo", "10 MB")), (30 * mb, Loc.F("ReceiveUpTo", "30 MB")), (100 * mb, Loc.F("ReceiveUpTo", "100 MB"))];
        var metered = LimitBox(SettingsItem.ReceiveMetered, S.ReceiveMetered, [(0, Loc.S("ReceiveWait")), .. sizes, (null, Loc.S("ReceiveSame"))],
            limit => Model.SetReceiveLimits(S.ReceiveWifi, limit));
        // When every file is asked for, no connection makes a difference.
        metered.IsEnabled = S.ReceiveWifi != 0;
        Add(p, SettingsItem.ReceiveWifi, LimitBox(SettingsItem.ReceiveWifi, S.ReceiveWifi,
            [(0, Loc.S("ReceiveAlwaysAsk")), .. sizes, (1000 * mb, Loc.F("ReceiveUpTo", "1 GB")), (null, Loc.S("ReceiveAny"))], limit =>
            {
                Model.SetReceiveLimits(limit, S.ReceiveMetered);
                metered.IsEnabled = limit != 0;
            }));
        Add(p, SettingsItem.ReceiveMetered, metered);
    }

    static ComboBox LimitBox(SettingsItem item, long? current, (long? Bytes, string Text)[] choices, Action<long?> changed) =>
        Choice(item.Title, 180, choices.Select(c => c.Text), Array.FindIndex(choices, c => c.Bytes == current), chosen => changed(choices[chosen].Bytes));
}
