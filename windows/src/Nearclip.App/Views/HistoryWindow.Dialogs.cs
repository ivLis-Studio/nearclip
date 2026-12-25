using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.Core;

namespace Nearclip.App.Views;

// What is asked over the history: snippets, names of folders, shortcuts and keywords.
public abstract partial class HistoryWindow
{
    HistoryDialog? _dialog;

    /// <summary>Shows a dialog over the history. It is there when this returns.</summary>
    private protected abstract void Open(HistoryDialog dialog);

    private protected abstract void Remove(HistoryDialog dialog);

    /// <summary>Asks for something, which keeps the history open, also without the keys. True: the user agreed.</summary>
    private protected async Task<bool> AskAsync(HistoryDialog dialog)
    {
        if (_keepOpen || Model.IsLocked) return false;
        (_keepOpen, _dialog) = (true, dialog);
        Open(dialog);
        // At once: what the user types next is for it.
        dialog.TakeFocus();
        var agrees = await dialog.Answer;
        (_keepOpen, _dialog) = (false, null);
        Remove(dialog);
        if (IsOpen) TakeKeys();
        return agrees;
    }

    /// <summary>The menu that something was opened from gives the focus back to where that was before. It stays in this part instead, for as long as that shows.</summary>
    private protected void KeepFocusIn(UIElement part) => part.LosingFocus += (_, e) =>
    {
        if (part.Visibility == Visibility.Visible && Tree.IsWithin(e.NewFocusedElement, _root) && !Tree.IsWithin(e.NewFocusedElement, part)) e.TryCancel();
    };

    // ------------------------------------------------------------------ folders for pinned items (DESIGN.md §9.5)

    void Toggle(FolderRow folder)
    {
        Model.SetFolderOpen(folder.Name, !folder.IsOpen);
        if (RowOf(folder.Name) is { } row) GoTo(row);
    }

    public async void NewFolder(IReadOnlyList<ClipItem> items)
    {
        if (await AskFolderNameAsync("") is not { } name) return;
        Model.MoveTo(items, name);
        EndPicking();
    }

    public async void RenameFolder(string folder)
    {
        if (await AskFolderNameAsync(folder) is { } name) Rename(folder, name);
    }

    private protected virtual void Rename(string folder, string name) => Model.RenameFolder(folder, name);

    async Task<string?> AskFolderNameAsync(string current)
    {
        var box = new TextBox { Text = current, MaxLength = 40, SelectionStart = 0, SelectionLength = current.Length };
        AutomationProperties.SetName(box, Loc.S("FolderName"));
        var dialog = new HistoryDialog(Loc.S("FolderName"), box, box, Loc.S("Save"), Loc.S("Cancel")) { IsDraft = true, CanAgree = current.Length > 0 };
        box.TextChanged += (_, _) => dialog.CanAgree = GroupRules.FolderName(box.Text).Length > 0;
        return await AskAsync(dialog) ? GroupRules.FolderName(box.Text) : null;
    }

    // ------------------------------------------------------------------ keywords (DESIGN.md §10.1)

    /// <summary>What changes the keywords of an item, for as long as it is there.</summary>
    private protected KeywordEditor? _keywords;

    /// <summary>Shows the editor until the user is through with it.</summary>
    private protected abstract Task ShowAsync(KeywordEditor keywords);

    private protected abstract KeywordEditor NewKeywordEditor(ClipItem item);

    public async void EditKeywords(ClipItem item)
    {
        if (!item.CanPin || _keepOpen || _keywords is not null) return;
        // The large view can have it from before a change.
        item = _flat.Find(i => i.Ids.Contains(item.Id)) ?? item;
        SelectRow(item);
        _keywords = NewKeywordEditor(item);
        await ShowAsync(_keywords);
        // Every change is saved at once, and what is still in the field counts too.
        _keywords.Add();
        _keywords = null;
        // It may be among the pinned items now.
        if (_list.SelectedItem is { } row) BringIntoView(row);
    }

    // ------------------------------------------------------------------ shortcuts for pinned items (DESIGN.md §9.2)

    public async void SetShortcut(ClipItem item)
    {
        var recorder = new ShortcutRecorder(item);
        var dialog = new HistoryDialog(Loc.S("ShortcutTitle"), recorder.Content, recorder.Field, Loc.S("Save"), Loc.S("Cancel")) { CanAgree = false };
        recorder.Changed += () => dialog.CanAgree = recorder.Keys is not null;
        // The keys that are in use can be tried, too.
        Host.SuspendHotKeys();
        var agrees = await AskAsync(dialog);
        Host.ResumeHotKeys();
        if (agrees && recorder.Keys is { } keys && !Host.Shortcuts.Set(item, keys)) Model.Show(Loc.S("ShortcutTaken"), NoticeTone.Warning);
        Refresh();
    }

    public void RemoveShortcut(ClipItem item)
    {
        Host.Shortcuts.Remove(item);
        Refresh();
    }

    // ------------------------------------------------------------------ snippets (DESIGN.md §7.1)

    /// <summary>Once the key that pressed the button is through: Enter would begin a line in the text that opens.</summary>
    internal void NewSnippet() => DispatcherQueue.TryEnqueue(() => _ = EditSnippetAsync(null));

    public void EditSnippet(ClipItem item) => _ = EditSnippetAsync(item);

    async Task EditSnippetAsync(ClipItem? item)
    {
        if (Model.IsLocked || _keepOpen) return;
        var box = new TextBox
        {
            Text = item?.Text ?? "", PlaceholderText = Loc.S("Snippet_Placeholder"), AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = 180, MaxLength = 100_000,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(box, Loc.S("NewSnippet"));
        var (folder, chosen) = FolderPicker(item?.Folder ?? "");
        var before = KeywordEditor.Joined(item?.Keywords ?? []);
        var keywords = new TextBox { Text = before, Header = Loc.S("KeywordsTitle"), PlaceholderText = Loc.S("KeywordsCommas"), MaxLength = KeywordEditor.MaxInput };
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(box);
        content.Children.Add(new TextBlock { Text = Loc.S("InsertLabel"), FontSize = 12, Style = Themed.Style("TextSecondary"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(PlaceholderButtons(box));
        content.Children.Add(folder);
        content.Children.Add(keywords);
        var dialog = new HistoryDialog(Loc.S(item is null ? "NewSnippet" : "Edit"), content, box, Loc.S("Save"), Loc.S("Cancel"))
        {
            IsDraft = true, CanAgree = box.Text.Trim().Length > 0,
        };
        box.TextChanged += (_, _) => dialog.CanAgree = box.Text.Trim().Length > 0;
        if (!await AskAsync(dialog)) return;
        var text = box.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        var words = keywords.Text == before ? null : KeywordEditor.Split(keywords.Text);
        var saved = item is null ? Model.SaveSnippet(text, chosen(), words) : Model.EditSnippet(item, text, chosen(), words);
        if (!saved) Model.Show(Loc.S("TooLarge"), NoticeTone.Warning);
    }

    /// <summary>"Folder" in the editor: none, one of the folders, or a new one with a box for its name (DESIGN.md §9.5).</summary>
    static (FrameworkElement Row, Func<string> Chosen) FolderPicker(string current)
    {
        var folders = Model.Folders;
        if (current.Length > 0 && !folders.Contains(current)) folders.Add(current);
        var choice = new ComboBox { Header = Loc.S("FolderLabel"), HorizontalAlignment = HorizontalAlignment.Stretch };
        choice.Items.Add(Loc.S("FolderNone"));
        foreach (var folder in folders) choice.Items.Add(folder);
        choice.Items.Add(Loc.S("FolderNew"));
        choice.SelectedIndex = folders.IndexOf(current) + 1;
        var name = new TextBox { PlaceholderText = Loc.S("FolderName"), MaxLength = 40, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(name, Loc.S("FolderName"));
        bool IsNew() => choice.SelectedIndex > folders.Count;
        choice.SelectionChanged += (_, _) =>
        {
            name.Visibility = IsNew() ? Visibility.Visible : Visibility.Collapsed;
            if (IsNew()) name.Focus(FocusState.Programmatic);
        };
        var row = new StackPanel { Spacing = 6 };
        row.Children.Add(choice);
        row.Children.Add(name);
        return (row, () => IsNew() ? name.Text : choice.SelectedIndex > 0 ? folders[choice.SelectedIndex - 1] : "");
    }

    /// <summary>"Fill in when copying" (DESIGN.md §8.5): each button puts its placeholder where the cursor is.</summary>
    static Grid PlaceholderButtons(TextBox box)
    {
        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        (string Label, string Placeholder)[] buttons =
        [
            (Loc.S("InsertDate"), "{date}"), (Loc.S("InsertTime"), "{time}"), (Loc.S("InsertWeekday"), "{weekday}"), (Loc.S("InsertClipboard"), "{clipboard}"),
        ];
        for (var i = 0; i < 2; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (var i = 0; i < buttons.Length; i++)
        {
            var (label, placeholder) = buttons[i];
            var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            button.SetWrappingText(label);
            button.Click += (_, _) =>
            {
                var at = box.SelectionStart;
                box.SelectedText = placeholder;
                box.Select(at + placeholder.Length, 0);
                box.Focus(FocusState.Programmatic);
            };
            Grid.SetRow(button, i / 2);
            Grid.SetColumn(button, i % 2);
            grid.Children.Add(button);
        }
        return grid;
    }
}
