using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Windows.System;

namespace Nearclip.App.Views;

/// <summary>The content of "Shortcut for this item" (DESIGN.md §9.2): what the keys do, the field that takes them, and why some cannot be
/// used.</summary>
internal sealed class ShortcutRecorder
{
    static AppHost Host => AppHost.Current;

    readonly ClipItem _item;
    readonly Button _field = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 56, FontSize = 18 };
    readonly TextBlock _problem = new() { FontSize = 12, Style = Themed.Style("TextWarning"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    /// <summary>The keys that were pressed, once they can be used.</summary>
    public HotKey? Keys { get; private set; }
    public FrameworkElement Content { get; }

    public ShortcutRecorder(ClipItem item)
    {
        _item = item;
        Show(Host.Shortcuts.For(item)?.ToString() ?? Loc.S("ShortcutPrompt"));
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock { Text = Loc.S("ShortcutInfoPaste"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(_field);
        content.Children.Add(_problem);
        Content = content;
    }

    /// <summary>The dialog saves only keys that work.</summary>
    public void Attach(ContentDialog dialog)
    {
        dialog.IsPrimaryButtonEnabled = false;
        dialog.Opened += (_, _) =>
        {
            Host.SuspendHotKeys();
            _field.Focus(FocusState.Programmatic);
        };
        dialog.Closed += (_, _) => Host.ResumeHotKeys();
        _field.PreviewKeyDown += (_, e) =>
        {
            var keys = ShortcutInput.Read(e.Key);
            // The keys of the dialog itself.
            if (keys.Modifiers is 0 or Native.MOD_SHIFT && e.Key is VirtualKey.Escape or VirtualKey.Enter or VirtualKey.Tab) return;
            e.Handled = true;
            Take(keys);
            dialog.IsPrimaryButtonEnabled = Keys is not null;
        };
    }

    void Take(HotKey keys)
    {
        Keys = null;
        if (!keys.IsSet)
        {
            Show(ShortcutInput.Incomplete(keys));
            return;
        }
        Show(keys.ToString());
        var problem = !ShortcutInput.HasModifier(keys) ? Loc.F("ShortcutModifier", "Ctrl, Alt, Win") : Host.AreFree(keys, _item) ? null : Loc.S("ShortcutTaken");
        _problem.Text = problem ?? "";
        _problem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        if (problem is null) Keys = keys;
        Narration.Say(_field, keys + (problem is null ? "" : ". " + problem));
    }

    void Show(string text)
    {
        _field.Content = text;
        AutomationProperties.SetName(_field, Loc.Plain(Loc.S("ShortcutTitle") + ": " + text));
    }
}
