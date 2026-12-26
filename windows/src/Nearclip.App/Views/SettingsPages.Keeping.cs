using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>What the history takes on this PC, how long it stays, and a copy of it (DESIGN.md §7.3, §9.10, §9.11, §12.2).</summary>
internal sealed partial class SettingsPages
{
    TextBlock? _used, _clipCount, _pinCount, _imageSize, _fileSize, _textSize;
    Grid? _storageBar;
    Button? _clearButton, _deleteFiles;
    bool _isCounting, _countsAgain;

    void AddKeeping(StackPanel p)
    {
        p.Children.Add(Gap());
        p.Children.Add(Row(SettingsItem.Storage, StorageCard()));
        p.Children.Add(EarlierCard());

        p.Children.Add(Section(Loc.S("GroupKeep")));
        Add(p, SettingsItem.RetentionText, Retention(SettingsItem.RetentionText.Title, Model.RetentionText, days => Model.SetRetention(days, Model.RetentionImages)));
        Add(p, SettingsItem.RetentionImages, Retention(SettingsItem.RetentionImages.Title, Model.RetentionImages, days => Model.SetRetention(Model.RetentionText, days)));
        AddRules(p);

        p.Children.Add(Section(Loc.S("GroupSearch")));
        AddSwitch(p, SettingsItem.SearchImages, S.SearchImages, Model.SetSearchImages);

        p.Children.Add(Section(Loc.S("BackupTitle")));
        var create = new Button { Content = Loc.S("BackupCreate") };
        create.Click += (_, _) => _ = BackupDialog.BackUpAsync(_window);
        var restore = new Button { Content = Loc.S("BackupRestore") };
        restore.Click += (_, _) => _ = BackupDialog.RestoreAsync(_window);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        buttons.Children.Add(create);
        buttons.Children.Add(restore);
        Add(p, SettingsItem.Backup, buttons);
        _clearButton = new Button { Content = Loc.S("Hist_ClearButton") };
        _clearButton.Click += async (_, _) =>
        {
            var d = Dialog(Loc.S("Hist_ClearConfirmTitle"), Loc.S("Hist_ClearConfirmBody"), Loc.S("Hist_ClearConfirm"));
            if (await d.ShowAsync() == ContentDialogResult.Primary) Model.ClearHistory();
        };
        Add(p, SettingsItem.Clear, _clearButton);
        RefreshStorage();
    }

    /// <summary>How long to keep something: a day, a week, a month or forever (DESIGN.md §9.10).</summary>
    static ComboBox Retention(string name, int current, Action<int> changed)
    {
        int[] days = [1, 7, 30, 0];
        return Choice(name, 180, new[] { "Hist_1Day", "Hist_7Days", "Hist_30Days", "Hist_Forever" }.Select(Loc.S), Array.IndexOf(days, current), chosen => changed(days[chosen]));
    }

    // ------------------------------------------------------------------ storage on this PC (PROTOCOL.md §12.9)

    /// <summary>How much there is of what, as a bar and in numbers.</summary>
    Border StorageCard()
    {
        var card = new StackPanel { Spacing = 14 };
        var head = new Grid { ColumnSpacing = 18 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _used = new TextBlock { FontSize = 20, FontWeight = Loc.Strong, TextWrapping = TextWrapping.Wrap };
        head.Children.Add(_used);
        _clipCount = new TextBlock { FontSize = 12 };
        _pinCount = new TextBlock { FontSize = 12 };
        var counts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var (name, count, gap) in new[] { ("Hist_Clips", _clipCount, 0), ("Section_Pinned", _pinCount, 10) })
        {
            counts.Children.Add(new TextBlock { Text = Loc.S(name), FontSize = 12, Style = St("TextSecondary"), Margin = new Thickness(gap, 0, 0, 0) });
            counts.Children.Add(count);
        }
        Grid.SetColumn(counts, 1);
        head.Children.Add(counts);
        card.Children.Add(head);
        _storageBar = new Grid { Height = 8, ColumnSpacing = 3 };
        card.Children.Add(_storageBar);

        var foot = new Grid { ColumnSpacing = 18 };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var parts = new WrapPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        (_imageSize, _fileSize, _textSize) = (Part("FillIris", "Storage_Images"), Part("FillOnline", "Storage_Files"), Part("FillWarning", "Filter_Text"));
        foot.Children.Add(parts);
        _deleteFiles = new Button { Content = Loc.S("Storage_DeleteButton"), IsEnabled = false };
        _deleteFiles.Click += async (_, _) =>
        {
            var d = Dialog("", Loc.S("Storage_DeleteConfirm"), Loc.S("Delete"));
            d.Title = null;
            if (await d.ShowAsync() != ContentDialogResult.Primary) return;
            Model.DeleteReceivedFiles();
            RefreshStorage();
        };
        Grid.SetColumn(_deleteFiles, 1);
        foot.Children.Add(_deleteFiles);
        card.Children.Add(foot);
        return new Border { Child = card, Padding = new Thickness(18, 14, 16, 14), CornerRadius = new CornerRadius(4), Style = St("CardBorder") };

        // The color it has in the bar, what it is, and how much.
        TextBlock Part(string style, string name)
        {
            var size = new TextBlock { FontSize = 12, Style = St("TextSecondary") };
            var part = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 8, 0) };
            part.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Style = St(style), VerticalAlignment = VerticalAlignment.Center });
            part.Children.Add(new TextBlock { Text = Loc.S(name), FontSize = 12 });
            part.Children.Add(size);
            parts.Children.Add(part);
            return size;
        }
    }

    /// <summary>Looking at the disk takes a moment, and while a history comes in there is something new all the time.</summary>
    async void RefreshStorage()
    {
        if (_clipCount is null || _pinCount is null || _clearButton is null) return;
        _clipCount.Text = Model.Items.Count.ToString("N0");
        _pinCount.Text = Model.History.PinnedCount.ToString("N0");
        _clearButton.IsEnabled = Model.Items.Count > 0;
        _countsAgain = true;
        if (_isCounting) return;
        _isCounting = true;
        while (_countsAgain)
        {
            _countsAgain = false;
            var (usage, texts) = await Task.Run(() => (Model.Usage(), TextBytes()));
            if (_used is null || _storageBar is null || _imageSize is null || _fileSize is null || _textSize is null || _deleteFiles is null) break;
            _used.Text = Loc.F("StorageUsed", Format.Bytes(usage.ImageBytes + usage.FileBytes + texts));
            _imageSize.Text = Loc.F("Storage_ImagesValue", usage.Images.ToString("N0"), Format.Bytes(usage.ImageBytes));
            _fileSize.Text = Loc.F("Storage_FilesValue", usage.Files.ToString("N0"), Format.Bytes(usage.FileBytes));
            _textSize.Text = Format.Bytes(texts);
            _deleteFiles.IsEnabled = usage.Files > 0;
            ShowParts(_storageBar, (usage.ImageBytes, "FillIris"), (usage.FileBytes, "FillOnline"), (texts, "FillWarning"));
        }
        _isCounting = false;
    }

    /// <summary>As wide as their share. A very small one can still be seen.</summary>
    static void ShowParts(Grid bar, params (long Bytes, string Style)[] parts)
    {
        bar.Children.Clear();
        bar.ColumnDefinitions.Clear();
        foreach (var (bytes, style) in parts.Where(part => part.Bytes > 0).DefaultIfEmpty((1, "TileSubtle")))
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(bytes, GridUnitType.Star), MinWidth = 8 });
            var part = new Border { CornerRadius = new CornerRadius(4), Style = St(style) };
            Grid.SetColumn(part, bar.Children.Count);
            bar.Children.Add(part);
        }
    }

    /// <summary>What the texts take on the disk, with their formats and everything else there is to know about the items. The other files are pictures.</summary>
    static long TextBytes()
    {
        static IEnumerable<FileInfo> Files(string folder) =>
            new DirectoryInfo(Path.Combine(Host.DataDirectory, "state", folder)) is { Exists: true } found ? found.EnumerateFiles() : [];
        try { return Files("history").Concat(Files("blobs").Where(file => file.Extension is ".txt" or ".fmt")).Sum(file => file.Length); }
        catch (IOException) { return 0; }
    }
}
