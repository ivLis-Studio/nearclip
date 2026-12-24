using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>"Back up…" and "Restore…" (DESIGN.md §9.11, PROTOCOL.md §14.7): one dialog that goes on from the password to the result.</summary>
internal sealed class BackupDialog
{
    public const string Extension = ".nearclip";
    const int LeastPassword = 8;

    /// <summary>From the question for Windows Hello until the dialog is closed. A window shows one dialog at a time.</summary>
    static bool s_open;

    readonly Window _window;
    readonly ContentDialog _dialog;
    readonly StackPanel _content = new() { Spacing = 12, MinWidth = 320 };
    readonly CancellationTokenSource _closed = new();
    TaskCompletionSource<bool>? _pressed;

    static AppModel Model => AppHost.Current.Model;

    BackupDialog(Window window, string title)
    {
        _window = window;
        var root = (FrameworkElement)window.Content;
        _dialog = new ContentDialog
        {
            XamlRoot = root.XamlRoot,
            RequestedTheme = root.ActualTheme,
            Title = Loc.S(title),
            Content = new ScrollViewer { Content = _content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 12, 0) },
        };
        _dialog.PrimaryButtonClick += (_, e) =>
        {
            e.Cancel = true; // it stays open for what comes next
            _pressed?.TrySetResult(true);
        };
        _dialog.Closed += (_, _) => Stop();
        window.Closed += (_, _) => Stop();
    }

    void Stop()
    {
        _closed.Cancel();
        _pressed?.TrySetResult(false);
    }

    public static Task BackUpAsync(Window window) => OpenAsync(window, async () =>
    {
        var (all, texts) = await Task.Run(() => (Model.Node.BackupContents(), Model.Node.BackupContents(includeImages: false)));
        var dialog = new BackupDialog(window, "BackupTitle");
        await dialog.ShowAsync(dialog.AskAndSaveAsync(all, texts));
    });

    /// <param name="path">A backup that was opened in File Explorer. Without one the user picks it.</param>
    public static Task RestoreAsync(Window window, string? path = null) => OpenAsync(window, async () =>
    {
        if (path is null)
        {
            var picker = new FileOpenPicker(window.AppWindow.Id) { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(Extension);
            path = (await picker.PickSingleFileAsync())?.Path;
            if (string.IsNullOrEmpty(path)) return;
        }
        var file = path;
        // Nobody types a password for a file that is no backup.
        var problem = await Task.Run(() =>
        {
            try
            {
                using var stream = File.OpenRead(file);
                NearclipNode.CheckBackup(stream);
                return null;
            }
            catch (Exception e) { return e; }
        });
        var dialog = new BackupDialog(window, "RestoreButton");
        await dialog.ShowAsync(problem is null ? dialog.AskAndReadAsync(file) : dialog.FailAsync(problem));
    });

    static async Task OpenAsync(Window window, Func<Task> show)
    {
        if (s_open) return;
        s_open = true;
        try
        {
            // A window that just opened cannot show a dialog before its content is there.
            var root = (FrameworkElement)window.Content;
            if (!root.IsLoaded)
            {
                var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                root.Loaded += (_, _) => loaded.TrySetResult();
                await loaded.Task;
            }
            if (!Model.IsLocked || await Model.UnlockAsync(WindowHelper.Hwnd(window))) await show();
        }
        catch (Exception e) { Log.Write("backup dialog: " + e); }
        finally { s_open = false; }
    }

    /// <param name="steps">What goes on in the dialog. Its first step is there already.</param>
    async Task ShowAsync(Task steps)
    {
        try { await _dialog.ShowAsync(); }
        finally { Stop(); } // also when it cannot be shown because the window has another dialog open
        await steps;
    }

    // ------------------------------------------------------------------ steps

    async Task AskAndSaveAsync(BackupSummary all, BackupSummary texts)
    {
        var form = new StackPanel { Spacing = 12 };
        var password = new PasswordBox { Header = Loc.S("BackupPassword") };
        var repeat = new PasswordBox { Header = Loc.S("BackupRepeat") };
        var problem = Problem();
        form.Children.Add(password);
        form.Children.Add(repeat);
        form.Children.Add(problem);
        form.Children.Add(RuleEditor.Caption(Loc.S("BackupPasswordInfo")));
        var images = all.Images > 0 ? RuleEditor.AddSwitch(form, Loc.F("BackupImages", Format.Bytes(all.ImageBytes)), true) : null;
        var items = new TextBlock { Style = Themed.Style("TextSecondary"), TextWrapping = TextWrapping.Wrap };
        form.Children.Add(items);
        void Count() => items.Text = Items(images?.IsOn == true ? all : texts);
        void Check()
        {
            // As soon as the second one cannot become the first any more.
            Say(problem, password.Password.StartsWith(repeat.Password, StringComparison.Ordinal) ? null : Loc.S("BackupMismatch"));
            _dialog.IsPrimaryButtonEnabled = password.Password.Length >= LeastPassword && password.Password == repeat.Password;
        }
        password.PasswordChanged += (_, _) => Check();
        repeat.PasswordChanged += (_, _) => Check();
        if (images is not null) images.Toggled += (_, _) => Count();
        Count();

        Show("Cancel", "Save", form);
        Check();
        while (await PressedAsync())
        {
            var (secret, withImages) = (password.Password, images?.IsOn == true);
            if (await PickNewFileAsync() is not { } path) continue;
            try
            {
                var made = await RunAsync([Text("BackupRunning")], (progress, cancel) => Model.Node.SaveBackup(path, secret, withImages, progress, cancel));
                ShowResult(true, Loc.F("BackupDone", made.Clips.ToString("N0", CultureInfo.CurrentUICulture)));
                return;
            }
            catch (Exception e)
            {
                await Task.Run(() => DeleteEmpty(path));
                if (e is OperationCanceledException) return;
                Log.Write("backup: " + e.Message);
                Show("Cancel", "Save", form);
                Say(problem, Loc.S("BackupFailed"));
            }
        }
    }

    async Task<string?> PickNewFileAsync()
    {
        var picker = new FileSavePicker(_window.AppWindow.Id)
        {
            SuggestedStartLocation = PickerLocationId.DocumentsLibrary, DefaultFileExtension = Extension,
            SuggestedFileName = "Nearclip " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
        picker.FileTypeChoices.Add(Loc.Raw("BackupFile"), [Extension]);
        return await picker.PickSaveFileAsync() is { Path: { Length: > 0 } path } ? path : null;
    }

    /// <summary>The dialog of Windows may have made a file with the new name that nothing was written to.</summary>
    static void DeleteEmpty(string path)
    {
        try { if (new FileInfo(path) is { Exists: true, Length: 0 }) File.Delete(path); }
        catch (Exception e) { Log.Write("backup: " + e.Message); }
    }

    async Task AskAndReadAsync(string path)
    {
        var password = new PasswordBox { Header = Loc.S("BackupPassword") };
        var problem = Problem();
        var question = Text("RestoreOpen");
        void Ask()
        {
            password.IsEnabled = true;
            Show("Cancel", "OK", question, password, problem);
            _dialog.IsPrimaryButtonEnabled = password.Password.Length > 0;
        }
        password.PasswordChanged += (_, _) =>
        {
            Say(problem, null);
            _dialog.IsPrimaryButtonEnabled = password.Password.Length > 0;
        };
        try
        {
            Ask();
            while (await PressedAsync())
            {
                var secret = password.Password;
                try
                {
                    password.IsEnabled = false;
                    using var backup = await RunAsync([question, password], (progress, cancel) => NearclipNode.ReadBackup(File.OpenRead(path), secret, progress, cancel));
                    await RestoreAsync(backup);
                    return;
                }
                catch (BackupException e) when (e.Error == BackupError.Password)
                {
                    Ask();
                    Say(problem, Loc.S("RestoreWrongPassword"));
                    password.SelectAll();
                    password.Focus(FocusState.Programmatic);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { await FailAsync(e); }
    }

    Task FailAsync(Exception e)
    {
        Log.Write("restore: " + e.Message);
        ShowResult(false, Loc.S((e as BackupException)?.Error switch
        {
            BackupError.Format => "RestoreNotBackup",
            BackupError.Version => "RestoreNewer",
            _ => "RestoreDamaged",
        }));
        return Task.CompletedTask;
    }

    /// <summary>The backup is fine: says what is in it, and restores it when the user wants that.</summary>
    async Task RestoreAsync(BackupFile backup)
    {
        var summary = new StackPanel { Spacing = 4 };
        if (backup.Summary.Created > 0)
        {
            var day = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(backup.Summary.Created).LocalDateTime);
            summary.Children.Add(new TextBlock { Text = Loc.F("RestoreSummary", Format.Date(day)), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        }
        summary.Children.Add(new TextBlock { Text = Items(backup.Summary), TextWrapping = TextWrapping.Wrap });
        Show("Cancel", "RestoreButton", summary, RuleEditor.Caption(Loc.S("RestoreInfo")));
        if (!await PressedAsync()) return;
        RestoreResult result;
        try { result = await RunAsync([Text("RestoreRunning")], (progress, cancel) => Model.Node.RestoreBackup(backup, progress, cancel)); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The file was fine a moment ago, so this is about the storage of this PC.
            Log.Write("restore: " + e.Message);
            ShowResult(false, Loc.S("Files_AcceptError"));
            return;
        }
        ShowResult(true, Loc.F("RestoreDone", result.Added.ToString("N0", CultureInfo.CurrentUICulture), result.Known.ToString("N0", CultureInfo.CurrentUICulture)));
    }

    // ------------------------------------------------------------------ the dialog

    /// <summary>Shows the next step.</summary>
    /// <param name="next">The button that goes on; null: there is only the one that closes.</param>
    void Show(string close, string? next, params UIElement[] content)
    {
        _content.Children.Clear();
        foreach (var element in content) _content.Children.Add(element);
        _dialog.PrimaryButtonText = next is null ? "" : Loc.S(next);
        _dialog.CloseButtonText = Loc.S(close);
        _dialog.DefaultButton = next is null ? ContentDialogButton.Close : ContentDialogButton.Primary;
        _dialog.IsPrimaryButtonEnabled = true;
        // What had the focus is gone, which leaves it to Cancel. It belongs to the first field, or else to the button that goes on.
        if (next is not null && _dialog.IsLoaded)
            _dialog.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => (FocusManager.FindFirstFocusableElement(_dialog) as Control)?.Focus(FocusState.Programmatic));
    }

    /// <summary>Waits for the button that goes on. False: the dialog was closed.</summary>
    Task<bool> PressedAsync()
    {
        if (_closed.IsCancellationRequested) return Task.FromResult(false);
        _pressed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return _pressed.Task;
    }

    /// <summary>Works in the background under a bar that says how far it is. Closing the dialog ends it.</summary>
    async Task<T> RunAsync<T>(UIElement[] above, Func<IProgress<double>, CancellationToken, T> work)
    {
        var bar = new ProgressBar { Maximum = 1 };
        AutomationProperties.SetName(bar, Loc.Plain(((TextBlock)above[0]).Text));
        Show("Cancel", null, [.. above, bar]);
        var progress = new Progress<double>(value => bar.Value = value);
        return await Task.Run(() => work(progress, _closed.Token), _closed.Token);
    }

    void ShowResult(bool good, string text)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new FontIcon
        {
            Glyph = good ? "\uE930" : "\uE7BA", FontSize = 18, FontFamily = (FontFamily)Application.Current.Resources["Icons"],
            Style = Themed.Style(good ? "IconOnline" : "IconWarning"), VerticalAlignment = VerticalAlignment.Top,
        });
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(message, 1);
        row.Children.Add(message);
        Show("Done", null, row);
        Narration.Say(_dialog, text);
    }

    static TextBlock Text(string key) => new() { Text = Loc.S(key), TextWrapping = TextWrapping.Wrap };

    static TextBlock Problem() => new() { FontSize = 12, Style = Themed.Style("TextWarning"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    void Say(TextBlock problem, string? text)
    {
        if (text is not null && (problem.Visibility == Visibility.Collapsed || problem.Text != text)) Narration.Say(_dialog, text);
        problem.Text = text ?? "";
        problem.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    static string Items(BackupSummary contents) =>
        Loc.F("BackupItems", contents.Clips.ToString("N0", CultureInfo.CurrentUICulture), contents.Pinned.ToString("N0", CultureInfo.CurrentUICulture));
}
