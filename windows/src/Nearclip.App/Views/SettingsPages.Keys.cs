using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Windows.System;

namespace Nearclip.App.Views;

/// <summary>Shortcuts that work in every app, the keys of the history window, and the shortcuts of pinned items (DESIGN.md §9.1, §9.2, §12.2, §12.5).</summary>
internal sealed partial class SettingsPages
{
    StackPanel? _itemKeys;
    List<string>? _shownKeys;

    void AddKeys(StackPanel p)
    {
        p.Children.Add(Section(Loc.S("KeysAnywhere")));
        p.Children.Add(SectionInfo(Loc.S("KeysAnywhereInfo")));
        var (history, queue) = (SettingsItem.HistoryKeys, SettingsItem.QueueKeys);
        p.Children.Add(Row(history, ShortcutCard(history.Glyph, history.Title, HoldInfo, () => Host.HistoryKeys, () => Host.HotKeyRegistered, Host.SetHistoryKeys)));
        p.Children.Add(Row(queue, ShortcutCard(queue.Glyph, queue.Title, () => queue.Detail, () => S.QueueHotKey, () => Host.QueueKeysRegistered, Host.SetQueueKeys, removable: true)));

        p.Children.Add(Section(Loc.S("KeysInWindow")));
        p.Children.Add(WindowKeys());

        _itemKeys = new StackPanel { Spacing = 4 };
        _shownKeys = null;
        p.Children.Add(Row(SettingsItem.ItemKeys, _itemKeys));
        RefreshItemKeys();
    }

    /// <summary>Going through the items while the keys are held (DESIGN.md §12.5), in the words of the shortcut that is set.</summary>
    static string HoldInfo()
    {
        var (all, letter) = (Host.HistoryKeys.ToString(), HotKeyService.KeyName(Host.HistoryKeys.Key));
        return Loc.F("HoldInfo", all[..^(" + " + letter).Length], letter);
    }

    /// <summary>What the keys do in the history as it is set now.</summary>
    static Border WindowKeys()
    {
        var (isRow, pastes) = (S.Look == "bar", S.PasteAfterChoosing);
        (string What, string[] Keys)[] lines =
        [
            ("KeysChoose", isRow ? ["←", "→"] : ["↑", "↓"]), (pastes ? "ChoosePaste" : "Copy", ["Enter"]), (pastes ? "Copy" : "ChoosePaste", ["Alt", "Enter"]),
            ("CopyPlain", ["Shift", "Enter"]), ("KeysNumber", ["Ctrl", "1 – 9"]), ("ViewLarge", ["Space"]), ("KeywordsTitle", ["Ctrl", "K"]), ("Pin", ["Ctrl", "P"]),
            ("DeleteEverywhere", ["Ctrl", "Delete"]), ("KeysFilter", ["Ctrl", "Page Down", "Page Up"]),
        ];
        var list = new StackPanel { Padding = new Thickness(18, 6, 16, 6) };
        foreach (var (what, keys) in lines) list.Children.Add(Line(Loc.S(what), KeyCaps.New(keys)));
        return new Border { Child = list, CornerRadius = new CornerRadius(4), Style = St("CardBorder") };
    }

    // ------------------------------------------------------------------ pinned items (DESIGN.md §9.2)

    static IEnumerable<ClipItem> ItemsWithKeys() => S.ItemShortcuts.Count == 0 ? [] : Model.Items.Where(item => item.Pinned && Host.Shortcuts.For(item) is not null);

    void RefreshItemKeys()
    {
        if (_itemKeys is null) return;
        var isLocked = Model.IsLocked;
        var items = ItemsWithKeys().ToList();
        Renew(_itemKeys, ref _shownKeys, items.Count == 0 ? [] : isLocked ? ["locked"] : [.. items.Select(item => item.Id + Format.ShortTitle(item))], Rows);

        IEnumerable<UIElement> Rows()
        {
            if (items.Count == 0) yield break;
            yield return Section(SettingsItem.ItemKeys.Title);
            if (isLocked) yield return LockCard();
            else foreach (var item in items) yield return ItemCard(item);
        }

        // Without its shortcut the item goes from here, but not before the page is opened the next time: until then it can get another one.
        static SettingsCard ItemCard(ClipItem item) => ShortcutCard(item.Kind switch { ClipKind.Image => "\uE91B", ClipKind.Link => "\uE71B", _ => "\uE840" }, Format.ShortTitle(item), () => "",
            () => Host.Shortcuts.For(item) ?? default, () => true, keys =>
            {
                Host.ResumeHotKeys();
                if (keys.IsSet) return Host.AreFree(keys, item) && Host.Shortcuts.Set(item, keys);
                Host.Shortcuts.Remove(item);
                return true;
            }, removable: true);
    }

    // ------------------------------------------------------------------ the field for a shortcut

    /// <summary>A shortcut that works in every app. A click on the button takes new keys.</summary>
    /// <param name="info">What there is to say about it while nothing is wrong.</param>
    /// <param name="works">Whether Windows gave Nearclip the current keys.</param>
    /// <param name="set">False: the new ones are in use.</param>
    static SettingsCard ShortcutCard(string glyph, string title, Func<string> info, Func<HotKey> current, Func<bool> works, Func<HotKey, bool> set, bool removable = false)
    {
        var button = new Button { MinWidth = 160 };
        // Removing it is a button at the end of the field, so that the fields of all shortcuts line up.
        var remove = new Button
        {
            Style = St("SubtleIconButton"), Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 1, 0),
        };
        if (removable) button.Padding = new Thickness(34, 5, 34, 6);
        AutomationProperties.SetName(remove, Loc.S("ShortcutRemove") + ", " + title);
        ToolTipService.SetToolTip(remove, Loc.S("ShortcutRemove"));
        var content = new Grid();
        content.Children.Add(button);
        content.Children.Add(remove);
        var card = Card(glyph, title, "", content);
        void Show(bool free)
        {
            button.Content = current().IsSet ? current().ToString() : Loc.S("ShortcutSet");
            AutomationProperties.SetName(button, title + ", " + button.Content);
            remove.Visibility = removable && current().IsSet ? Visibility.Visible : Visibility.Collapsed;
            card.Description = free ? info() : Loc.S("Gen_ShortcutTaken");
        }
        Show(works() || !current().IsSet);
        var recording = false;
        button.Click += (_, _) =>
        {
            recording = true;
            Host.SuspendHotKeys();
            button.Content = Loc.S("Gen_TypeShortcut");
        };
        remove.Click += (_, _) => Show(set(default));
        void Stop()
        {
            if (!recording) return;
            recording = false;
            Host.ResumeHotKeys();
            Show(works() || !current().IsSet);
        }
        button.LostFocus += (_, _) => Stop();
        button.PreviewKeyDown += (_, e) =>
        {
            if (!recording) return;
            e.Handled = true;
            if (e.Key == VirtualKey.Escape) { Stop(); return; }
            var keys = ShortcutInput.Read(e.Key);
            if (!keys.IsSet)
            {
                button.Content = ShortcutInput.Incomplete(keys);
                return;
            }
            if (!ShortcutInput.HasModifier(keys)) return;
            recording = false;
            Show(set(keys));
        };
        return card;
    }
}
