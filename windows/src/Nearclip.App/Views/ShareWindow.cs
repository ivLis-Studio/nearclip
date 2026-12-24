using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.System;

namespace Nearclip.App.Views;

/// <summary>What another app shares, and where it goes (DESIGN.md §9.16). Enter sends it, Esc closes the window.</summary>
internal sealed class ShareWindow : Window
{
    const double Space = 20;

    readonly string _id;
    readonly SharedContent _content;
    readonly StackPanel _devices = new();
    readonly CheckBox _all;
    /// <summary>By device, the ones that are listed now.</summary>
    readonly Dictionary<string, CheckBox> _single = [];
    (string Id, string Name, string State, bool Able)[] _listed = [];
    readonly InfoBar _notice = new() { IsClosable = false, Severity = InfoBarSeverity.Warning };
    readonly Button _send = new() { Content = Loc.S("ShareSend"), Style = Themed.Style("AccentButtonStyle"), HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Button _cancel = new() { Content = Loc.S("Cancel"), HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly Grid _buttons = new() { ColumnSpacing = 8 };
    /// <summary>In place of the buttons while files are being read.</summary>
    readonly StackPanel _preparing = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    readonly DispatcherTimer _done = new() { Interval = TimeSpan.FromSeconds(1.2) };
    string? _problem;
    Task<string?>? _sending;
    bool _closed;

    static AppModel Model => AppHost.Current.Model;
    static double ContentWidth => 380 * WindowHelper.Growth;

    /// <param name="id">The folder where the content waits.</param>
    public ShareWindow(string id, SharedContent content)
    {
        _id = id;
        _content = content;
        Title = "Nearclip";
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true; // the app it comes from is in front
        AppWindow.SetPresenter(presenter);
        WindowHelper.SetIcon(this);

        _all = DeviceBox(Loc.S("ShareAll"), "");
        _all.IsChecked = true;
        _all.Checked += (_, _) =>
        {
            foreach (var box in _single.Values) box.IsChecked = false;
            UpdateSend();
        };
        _all.Unchecked += (_, _) => UpdateSend();
        _preparing.Children.Add(new TextBlock { Text = Loc.S("Files_Preparing"), Style = Themed.Style("TextSecondary") });
        _preparing.Children.Add(new ProgressBar { IsIndeterminate = true });

        var page = new StackPanel { Spacing = 12 };
        page.Children.Add(Preview());
        page.Children.Add(new TextBlock { Text = Loc.S("ShareTo"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
        page.Children.Add(_devices);
        page.Children.Add(_notice);
        _buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _buttons.Children.Add(_send);
        Grid.SetColumn(_cancel, 1);
        _buttons.Children.Add(_cancel);
        // Many devices scroll. The buttons stay where they are.
        var root = new Grid { Padding = new Thickness(Space), RowSpacing = 16 };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetRow(_buttons, 1);
        Grid.SetRow(_preparing, 1);
        root.Children.Add(_buttons);
        root.Children.Add(_preparing);
        Content = root;

        _send.Click += (_, _) => _ = SendAsync();
        _cancel.Click += (_, _) => Close();
        _done.Tick += (_, _) => Close();
        root.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Escape or VirtualKey.Enter)) return;
            e.Handled = true;
            if (e.Key == VirtualKey.Escape) Close();
            else _ = SendAsync();
        };
        root.Loaded += (_, _) =>
        {
            WindowHelper.FitToContent(this, ContentWidth);
            FocusButton();
        };
        Model.Changed += OnChanged;
        Closed += (_, _) => _ = LeaveAsync();
        Refresh();
    }

    public void Present()
    {
        WindowHelper.FitToContent(this, ContentWidth);
        WindowHelper.BringToFront(this);
    }

    void OnChanged(ModelChange change)
    {
        if ((change & (ModelChange.Members | ModelChange.Online | ModelChange.Settings)) != 0) Refresh();
    }

    // ------------------------------------------------------------------ what

    Border Preview()
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var isLink = _content.Text is { } link && GroupRules.IsLink(link);
        var tile = new Border
        {
            Width = 48, Height = 48, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Top, Style = Themed.Style(isLink ? "TileIris" : "TileSubtle"),
            Child = new FontIcon
            {
                Glyph = _content.Files is not null ? "\uE8A5" : _content.Image is not null ? "\uE91B" : isLink ? "\uE71B" : "\uE8E4", FontSize = 20,
                FontFamily = (FontFamily)Application.Current.Resources["Icons"], Style = Themed.Style(isLink ? "IconIris" : "IconSecondary"),
            },
        };
        row.Children.Add(tile);
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var what = new TextBlock { Text = What(), TextWrapping = TextWrapping.Wrap, MaxLines = 4, TextTrimming = TextTrimming.CharacterEllipsis };
        var size = new TextBlock { FontSize = 12, Style = Themed.Style("TextSecondary"), Visibility = Visibility.Collapsed };
        text.Children.Add(what);
        text.Children.Add(size);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        _ = LookAsync(tile, size);
        return new Border { Child = row, Padding = new Thickness(12), CornerRadius = new CornerRadius(8), Style = Themed.Style("CardBorder") };
    }

    string What()
    {
        if (_content.Image is not null) return Loc.S("Kind_Image");
        if (_content.Files is not { } files) return Format.Preview(_content.Text ?? "", 4);
        var names = files.Select(f => Path.GetFileName(Path.TrimEndingDirectorySeparator(f))).ToList();
        return string.Join("\n", names.Take(3)) + (names.Count > 3 ? "\n+" + (names.Count - 3).ToString(CultureInfo.CurrentUICulture) : "");
    }

    /// <summary>The picture itself, and the size of the files. Both can take a moment.</summary>
    async Task LookAsync(Border tile, TextBlock size)
    {
        try
        {
            if (_content.Files is { } files)
            {
                var bytes = await Task.Run(() => files.All(File.Exists) ? files.Sum(f => new FileInfo(f).Length) : (long?)null); // a folder is zipped when it is sent
                if (bytes is { } total) size.Text = Format.Bytes(total);
            }
            else if (_content.Image is { } image)
            {
                var data = await File.ReadAllBytesAsync(Path.Combine(SharedContent.FolderOf(_id), Path.GetFileName(image)));
                var picture = new BitmapImage { DecodePixelWidth = 96 };
                using (var stream = new MemoryStream(data)) await picture.SetSourceAsync(stream.AsRandomAccessStream());
                tile.Child = new Image { Source = picture, Stretch = Stretch.UniformToFill };
                var (w, h) = await ImageCodec.SizeAsync(data);
                size.Text = $"{w} × {h} · {Format.Bytes(data.Length)}";
            }
            size.Visibility = size.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception e) { Log.Write("share preview: " + e.Message); }
    }

    // ------------------------------------------------------------------ where

    static CheckBox DeviceBox(string name, string state)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        if (state.Length > 0) text.Children.Add(new TextBlock { Text = state, FontSize = 12, Style = Themed.Style("TextSecondary"), TextWrapping = TextWrapping.Wrap });
        // One line or two stand beside the middle of the box.
        var box = new CheckBox
        {
            Content = text, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 0, 0), MinHeight = 40,
        };
        AutomationProperties.SetName(box, Loc.Plain(state.Length > 0 ? name + ", " + state : name));
        return box;
    }

    /// <summary>The devices as they are now. What is checked stays checked.</summary>
    void Refresh()
    {
        if (_sending is not null) return;
        var devices = Model.OtherMembers.OrderBy(m => Model.IsOnline(m.Id) ? 0 : 1).ThenBy(m => m.AddedAt).Select(m => (m.Id, Name: Model.DeviceNameOf(m.Id),
            Why: Model.WhyNotTo(m, _content))).Select(m => (m.Id, m.Name, State: m.Why is null ? Model.ConnectionText(m.Id) : Loc.S(m.Why), Able: m.Why is null)).ToArray();
        if (_devices.Children.Count == 0 || !devices.SequenceEqual(_listed)) List(devices);
        _all.IsEnabled = devices.Any(d => d.Able);
        UpdateNotice();
        UpdateSend();
    }

    void List((string Id, string Name, string State, bool Able)[] devices)
    {
        _listed = devices;
        var picked = Picked;
        var focused = _single.FirstOrDefault(d => d.Value.FocusState != FocusState.Unfocused).Key;
        _single.Clear();
        _devices.Children.Clear();
        _devices.Children.Add(_all);
        foreach (var (id, name, state, able) in devices)
        {
            var box = DeviceBox(name, state);
            box.IsEnabled = able;
            box.IsChecked = able && picked.Contains(id);
            // Either all of them, or the ones that are picked.
            box.Checked += (_, _) => { _all.IsChecked = false; UpdateSend(); };
            box.Unchecked += (_, _) => UpdateSend();
            _single[id] = box;
            _devices.Children.Add(box);
        }
        if (focused is not null && _single.TryGetValue(focused, out var again)) again.Focus(FocusState.Programmatic);
    }

    HashSet<string> Picked => _single.Where(d => d.Value.IsChecked == true).Select(d => d.Key).ToHashSet();

    void UpdateNotice()
    {
        var (text, action, run) = Model.Settings.Paused ? (Model.PausedText, "Resume", () => Model.SetPaused(false))
            : _single.Count == 0 ? (Loc.S("Status_NoDevices"), "AddDevice_Ellipsis", (Action?)AddDevice)
            : (_problem is null ? "" : Loc.S(_problem), "", null);
        _notice.IsOpen = text.Length > 0;
        _notice.Message = text;
        _notice.ActionButton = null;
        if (run is not null)
        {
            var button = new Button { Content = Loc.S(action) };
            button.Click += (_, _) => run();
            _notice.ActionButton = button;
        }
        if (_notice.IsOpen) _notice.StartBringIntoView();
    }

    void AddDevice()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = false;
        AppHost.Current.ShowAddDevice();
    }

    void UpdateSend()
    {
        var picked = _all is { IsEnabled: true, IsChecked: true } || Picked.Count > 0;
        _send.IsEnabled = _sending is null && picked && !Model.Settings.Paused;
    }

    // ------------------------------------------------------------------ sending

    async Task SendAsync()
    {
        if (!_send.IsEnabled) return;
        _problem = null;
        _sending = Model.ShareAsync(_content, SharedContent.FolderOf(_id), _all.IsChecked == true ? null : Picked.ToList());
        foreach (var box in _single.Values.Append(_all)) box.IsEnabled = false;
        UpdateSend();
        UpdateNotice();
        SetPreparing(_content.Files is not null);
        var problem = await _sending;
        if (_closed) return;
        if (problem is null)
        {
            ShowSent();
            return;
        }
        _sending = null;
        _problem = problem;
        _listed = [];
        SetPreparing(false);
        Refresh();
        FocusButton();
        Narration.Say(Content, Loc.S(problem));
    }

    void SetPreparing(bool on)
    {
        _preparing.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        _buttons.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Keys only arrive while something in the window has the focus.</summary>
    void FocusButton() => (_send.IsEnabled ? _send : _cancel).Focus(FocusState.Programmatic);

    void ShowSent()
    {
        var sent = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        sent.Children.Add(new FontIcon
        {
            Glyph = "\uEC61", FontSize = 44, FontFamily = (FontFamily)Application.Current.Resources["Icons"], Style = Themed.Style("IconOnline"),
        });
        sent.Children.Add(new TextBlock { Text = Loc.S("ShareSent"), FontSize = 16, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center });
        ((Grid)Content).Children.Clear();
        Grid.SetRowSpan(sent, 2);
        ((Grid)Content).Children.Add(sent);
        Narration.Say(Content, Loc.S("ShareSent"));
        _done.Start();
    }

    /// <summary>What the user sent goes out even when the window is closed before it is ready.</summary>
    async Task LeaveAsync()
    {
        _closed = true;
        _done.Stop();
        Model.Changed -= OnChanged;
        if (_sending is not null) await _sending;
        await Task.Run(() => SharedContent.Delete(_id));
    }
}
