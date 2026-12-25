using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace Nearclip.App.Views;

internal sealed class FileTransfersWindow : Window
{
    readonly AppModel _model;
    readonly StackPanel _list = new() { Spacing = 10 };
    readonly ComboBox _device = new() { MinWidth = 170 };
    readonly Button _send = new() { Content = Loc.S("Files_Send") };
    readonly Button _sendLatest = new() { Content = Loc.S("Files_SendLatest") };
    readonly TextBlock _caption = new() { TextWrapping = TextWrapping.Wrap };
    bool _working;
    (string Id, string Status, string Label, string Peer, bool Library, bool Hidden, string? SavedTo)[] _displayed = [];
    readonly Dictionary<string, (ProgressBar Progress, TextBlock Bytes)> _progress = [];

    public FileTransfersWindow(AppModel model)
    {
        _model = model;
        Title = Loc.Raw("Files_Title");
        var root = new Grid { Padding = new Thickness(20), RowSpacing = 14 };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var header = new StackPanel { Spacing = 8 };
        header.Children.Add(new TextBlock { Text = Title, FontSize = 24, FontWeight = FontWeights.SemiBold });
        _device.Header = Loc.S("Files_Device");
        _device.DisplayMemberPath = nameof(MemberRecord.Name);
        _device.SelectionChanged += (_, _) => UpdateActions();
        header.Children.Add(_device);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_send);
        actions.Children.Add(_sendLatest);
        header.Children.Add(actions);
        header.Children.Add(_caption);
        root.Children.Add(header);
        var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        Content = root;
        _send.Click += SendFile;
        _sendLatest.Click += (_, _) =>
        {
            if (_device.SelectedItem is MemberRecord peer && _model.Items.FirstOrDefault(c => !c.Clip.Clip.IsCode) is { } item)
                _caption.Text = Loc.S(_model.SendTo(item, peer.Id) ? "Files_Queued" : "Files_Error");
        };
        WindowHelper.SetIcon(this);
        WindowHelper.CenterOnScreen(this, 530 * WindowHelper.Growth, 625 * WindowHelper.Growth);
        _model.Changed += Changed;
        Closed += (_, _) => _model.Changed -= Changed;
        RefreshDevices();
        Refresh();
    }

    void Changed(ModelChange change)
    {
        if (change.HasFlag(ModelChange.Members)) RefreshDevices();
        if (change.HasFlag(ModelChange.Transfers) || change.HasFlag(ModelChange.Online) || change.HasFlag(ModelChange.Members) ||
            change.HasFlag(ModelChange.Settings)) Refresh();
        else if (change.HasFlag(ModelChange.History)) UpdateActions();
    }

    void RefreshDevices()
    {
        var previouslySelected = (_device.SelectedItem as MemberRecord)?.Id;
        var devices = _model.OtherMembers.ToArray();
        _device.ItemsSource = devices;
        _device.SelectedItem = devices.FirstOrDefault(m => m.Id == previouslySelected) ?? devices.FirstOrDefault();
        UpdateActions();
    }

    void UpdateActions()
    {
        _send.IsEnabled = !_working && !_model.Settings.Paused && _device.SelectedItem is MemberRecord;
        _sendLatest.IsEnabled = _send.IsEnabled && _model.Items.Any(c => !c.Clip.Clip.IsCode);
    }

    void Refresh()
    {
        UpdateActions();
        var rows = _model.FileTransfers.Select(item => (item.Id, item.Status, StatusKey(item),
            _model.Members.FirstOrDefault(m => m.Id == item.Peer)?.Name ?? Loc.S("Files_Unknown"), item.InLibrary, item.Hidden, item.SavedTo)).ToArray();
        if (_displayed.SequenceEqual(rows) && _list.Children.Count > 0)
        {
            foreach (var item in _model.FileTransfers) UpdateProgress(item);
            return;
        }
        _displayed = rows;
        _progress.Clear();
        _list.Children.Clear();
        if (_model.FileTransfers.Count == 0)
            _list.Children.Add(new TextBlock { Text = Loc.S("Files_Empty"), TextWrapping = TextWrapping.Wrap });
        AddSection(_model.FileTransfers.Where(i => !i.Hidden), false);
        AddSection(_model.FileTransfers.Where(i => i.InLibrary), true);
    }

    void AddSection(IEnumerable<FileTransfer> files, bool library)
    {
        var items = files.ToList();
        if (items.Count == 0) return;
        _list.Children.Add(new TextBlock { Text = Loc.S(library ? "Files_Library" : "Files_Title"), FontWeight = FontWeights.SemiBold });
        var batches = new HashSet<string>();
        foreach (var item in items)
        {
            // A copied batch waiting for the user is one row, received or declined as a whole (DESIGN.md §7.3).
            if (!library && !item.Outgoing && item.Status == "offered" && item.Batch is { } batch)
            {
                if (batches.Add(batch)) _list.Children.Add(BatchRow(batch, items.Where(i => !i.Outgoing && i.Batch == batch && i.Status == "offered").ToList()));
                continue;
            }
            var column = new StackPanel { Spacing = 6 };
            column.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var peer = _model.Members.FirstOrDefault(m => m.Id == item.Peer)?.Name ?? Loc.S("Files_Unknown");
            column.Children.Add(new TextBlock { Text = $"{peer} · {Format.Bytes(item.Size)}", TextTrimming = TextTrimming.CharacterEllipsis });
            if (item.Status == "active" && item.Size > 0)
            {
                var progress = new ProgressBar();
                var bytes = new TextBlock();
                _progress[item.Id] = (progress, bytes);
                UpdateProgress(item);
                column.Children.Add(progress);
                column.Children.Add(bytes);
            }
            // One that is in the user's folder says where (DESIGN.md §9.13).
            column.Children.Add(new TextBlock
            {
                Text = item.SavedTo is { } place ? Loc.F("FileSavedTo", _model.FolderName(Path.GetDirectoryName(place) ?? place)) : Loc.S(StatusKey(item)),
                TextWrapping = TextWrapping.Wrap,
            });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (item.WaitReason == "wifi") actions.Children.Add(ReceiveNow(item));
            if (item.Status == "offered")
            {
                if (item.WaitReason != "wifi") actions.Children.Add(Action("Files_Accept", () => Accept(item)));
                actions.Children.Add(Action("Files_Decline", () => _model.Node.CancelFile(item.Id)));
            }
            else if (!item.Terminal)
                actions.Children.Add(Action("Cancel", () => _model.Node.CancelFile(item.Id)));
            else
            {
                if (item.Outgoing && item.Status == "failed")
                    actions.Children.Add(Action("Files_Retry", () =>
                    {
                        if (!_model.Node.RetryFile(item.Id)) _caption.Text = Loc.S("Files_Error");
                    }));
                if (item.SavedTo is { } file) actions.Children.Add(Action("FileShowExplorer", () => FileExplorer.Show(file)));
                if (library)
                {
                    var save = new Button { Content = Loc.S("Files_Save") };
                    save.Click += async (_, _) => await SaveFile(item);
                    actions.Children.Add(save);
                    var delete = new Button { Content = Loc.S("Files_Delete") };
                    delete.Click += async (_, _) => await ConfirmDelete(item);
                    actions.Children.Add(delete);
                }
                else actions.Children.Add(Action("Files_Hide", () => _model.Node.DismissFile(item.Id)));
            }
            column.Children.Add(actions);
            var row = new Border
            {
                Child = column, Padding = new Thickness(12), CornerRadius = new CornerRadius(8),
                Style = Themed.Style("CardBorder"),
            };
            if (library) AllowDragOut(row, item);
            _list.Children.Add(row);
        }
    }

    Border BatchRow(string batch, List<FileTransfer> files)
    {
        var first = files[0];
        var peer = _model.Members.FirstOrDefault(m => m.Id == first.Peer)?.Name ?? Loc.S("Files_Unknown");
        var column = new StackPanel { Spacing = 6 };
        column.Children.Add(new TextBlock
        {
            Text = Loc.F("Batch_Row", Math.Max(first.BatchCount, files.Count), peer, Format.Bytes(first.BatchTotal)),
            FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        column.Children.Add(new TextBlock
        {
            Text = string.Join(", ", files.OrderBy(f => f.Created).Select(f => f.Name)), TextTrimming = TextTrimming.CharacterEllipsis,
            Style = Themed.Style("TextSecondary"),
        });
        var waits = first.WaitReason == "wifi";
        if (waits) column.Children.Add(new TextBlock { Text = Loc.S("TransferWaitWifi"), TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var receive = new Button { Content = Loc.S(waits ? "ReceiveNow" : "Batch_Receive"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        receive.Click += (_, _) => _model.AcceptBatch(batch);
        actions.Children.Add(receive);
        actions.Children.Add(Action("Batch_Decline", () => _model.DeclineBatch(batch)));
        column.Children.Add(actions);
        return new Border
        {
            Child = column, Padding = new Thickness(12), CornerRadius = new CornerRadius(8),
            Style = Themed.Style("CardBorder"),
        };
    }

    /// <summary>For a file that waits for Wi-Fi (DESIGN.md §9.14). A copied batch only helps when all of it is there.</summary>
    Button ReceiveNow(FileTransfer item) => Action("ReceiveNow", () =>
    {
        if (item.Batch is { } batch) _model.AcceptBatch(batch);
        else Accept(item);
    });

    void Accept(FileTransfer item)
    {
        if (!_model.Node.AcceptFile(item.Id)) _caption.Text = Loc.S("Files_AcceptError");
    }

    /// <summary>A received file can be dragged into another app (DESIGN.md §7.1); it is decrypted when dropped.</summary>
    void AllowDragOut(UIElement row, FileTransfer item)
    {
        row.CanDrag = true;
        row.DragStarting += (_, e) =>
        {
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            e.Data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
            {
                var deferral = request.GetDeferral();
                try
                {
                    var path = WindowsFileName.PathIn(AppModel.DragFolder(item.Id), item.Name);
                    if (!File.Exists(path))
                        await Task.Run(() =>
                        {
                            using var output = File.Create(path);
                            _model.Node.ExportReceivedFile(item.Id, output);
                        });
                    request.SetData(new IStorageItem[] { await StorageFile.GetFileFromPathAsync(path) });
                }
                catch (Exception ex) { Log.Write("drag file: " + ex.Message); }
                finally { deferral.Complete(); }
            });
        };
    }

    void UpdateProgress(FileTransfer item)
    {
        if (!_progress.TryGetValue(item.Id, out var fields)) return;
        fields.Progress.Value = Math.Clamp(100d * item.Bytes / item.Size, 0, 100);
        fields.Bytes.Text = $"{Format.Bytes(item.Bytes)} / {Format.Bytes(item.Size)}";
    }

    static Button Action(string key, Action action)
    {
        var button = new Button { Content = Loc.S(key) };
        button.Click += (_, _) => action();
        return button;
    }

    string StatusKey(FileTransfer item) => item.WaitReason switch
    {
        "policy" => "Files_PolicyPause",
        "peer_policy" => "Files_PeerPause",
        "wifi" => "TransferWaitWifi",
        "stalled" => "Files_Checking",
        _ => TransferStatusKey(item),
    };

    string TransferStatusKey(FileTransfer item) => item.Status switch
    {
        "waiting" when !_model.Online.Contains(item.Peer) => "Files_WaitDevice",
        "waiting" when !_model.Node.SupportsFiles(item.Peer).GetValueOrDefault() => "Files_Update",
        "waiting" => "Files_WaitApproval",
        "offered" => "Files_Offer",
        "active" when !_model.Online.Contains(item.Peer) || _model.Settings.Paused => "Files_Resume",
        "active" => "Files_Active",
        "completed" => "Files_Received",
        "declined" => "Files_Declined",
        "cancelled" => "Files_Cancelled",
        _ => "Files_Failed",
    };

    async void SendFile(object sender, RoutedEventArgs args)
    {
        if (_device.SelectedItem is not MemberRecord peer) return;
        _working = true;
        UpdateActions();
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHelper.Hwnd(this));
            picker.FileTypeFilter.Add("*");
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            _caption.Text = Loc.S("Files_Preparing");
            await Task.Run(() => _model.Node.QueueFile(file.Path, peer.Id, file.Name));
            _caption.Text = Loc.S("Files_Queued");
        }
        catch (Exception e)
        {
            Log.Write("File send: " + e.Message);
            _caption.Text = Loc.S("Files_Error");
        }
        finally { _working = false; UpdateActions(); }
    }

    async Task ConfirmDelete(FileTransfer item)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = ((FrameworkElement)Content).XamlRoot,
            RequestedTheme = ((FrameworkElement)Content).ActualTheme,
            Title = Loc.S("Files_DeleteTitle"),
            Content = Loc.S("Files_DeleteBody"),
            PrimaryButtonText = Loc.S("Files_Delete"),
            CloseButtonText = Loc.S("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !_model.Node.DeleteReceivedFile(item.Id))
            _caption.Text = Loc.S("Files_DeleteError");
    }

    async Task SaveFile(FileTransfer item)
    {
        try
        {
            var name = WindowsFileName.Clean(item.Name);
            var extension = Path.GetExtension(name);
            var picker = new FileSavePicker { SuggestedFileName = Path.GetFileNameWithoutExtension(name) };
            picker.FileTypeChoices.Add(Loc.Raw("Files_FileType"), [string.IsNullOrEmpty(extension) ? "." : extension]);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHelper.Hwnd(this));
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            await using var output = await file.OpenStreamForWriteAsync();
            output.SetLength(0);
            await Task.Run(() => _model.Node.ExportReceivedFile(item.Id, output));
            await output.FlushAsync();
            _caption.Text = Loc.S("Files_Saved");
        }
        catch (Exception e)
        {
            Log.Write("File save: " + e.Message);
            _caption.Text = Loc.S("Files_SaveError");
        }
    }
}
