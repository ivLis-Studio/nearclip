using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>The menu of a history item, in the same order on every device (DESIGN.md §12.4): what is used often, and the rest under "More".</summary>
internal static class ClipMenu
{
    /// <summary>At most this many things to do with what a text says.</summary>
    const int MaxTextActions = 3;

    static AppHost Host => AppHost.Current;
    static AppModel Model => AppHost.Current.Model;

    /// <summary>A new menu each time one opens: only then is the text looked through, and it offers the devices that are connected
    /// at that moment. (A menu whose entries are replaced while it opens again does not react to clicks on them.)</summary>
    public static MenuFlyout For(ClipItem item)
    {
        var menu = new MenuFlyout();
        foreach (var entry in Entries(item)) menu.Items.Add(entry);
        return menu;
    }

    /// <summary>The menu of a folder (DESIGN.md §9.5).</summary>
    /// <param name="withKeys">It is a row of the list, where keys do the same.</param>
    public static MenuFlyout For(FolderRow folder, bool withKeys = true)
    {
        var delete = Entry(Loc.S("FolderDelete"), "\uE74D", () => Model.RemoveFolder(folder.Name), withKeys ? "Delete" : "");
        ToolTipService.SetToolTip(delete, Loc.S("FolderDeleteInfo"));
        return new MenuFlyout
        {
            Items =
            {
                Entry(Loc.S("SortingFill"), "\uE945", () => Host.ShowRule(folder.Name)),
                Entry(Loc.S("FolderRename"), "\uE8AC", () => Host.History?.RenameFolder(folder.Name), withKeys ? "F2" : ""), delete,
            },
        };
    }

    /// <summary>Where these items can go: out of their folder, into another one or into a new one.</summary>
    public static IEnumerable<MenuFlyoutItemBase> Folders(IReadOnlyList<ClipItem> items)
    {
        MenuFlyoutItem Choice(string text, string folder)
        {
            var choice = new ToggleMenuFlyoutItem { Text = text, IsChecked = items.All(i => i.Pinned && i.Folder == folder) };
            choice.Click += (_, _) => Model.MoveTo(items, folder);
            return choice;
        }
        yield return Choice(Loc.S("FolderNone"), "");
        foreach (var folder in Model.Folders) yield return Choice(folder, folder);
        yield return new MenuFlyoutSeparator();
        yield return Entry(Loc.S("FolderNew"), "\uE710", () => Host.History?.NewFolder(items));
    }

    static MenuFlyoutItem Entry(string text, string glyph, Action click, string shortcut = "")
    {
        var entry = new MenuFlyoutItem { Text = text, KeyboardAcceleratorTextOverride = shortcut };
        if (glyph.Length > 0) entry.Icon = new FontIcon { Glyph = glyph };
        entry.Click += (_, _) => click();
        return entry;
    }

    static MenuFlyoutSubItem Submenu(string text, string glyph, IEnumerable<MenuFlyoutItemBase> entries)
    {
        var menu = new MenuFlyoutSubItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        foreach (var entry in entries) menu.Items.Add(entry);
        return menu;
    }

    static IEnumerable<MenuFlyoutItemBase> Entries(ClipItem item)
    {
        var clip = item.Clip.Clip;
        // What the user does with an item as a rule comes first (DESIGN.md §10.5).
        var rule = Model.Settings.PasteAfterChoosing;
        foreach (var pastes in new[] { rule, !rule })
            yield return Entry(Loc.S(pastes ? "ChoosePaste" : "Copy"), pastes ? "\uE77F" : "\uE8C8", () => Host.History?.Take(item, pastes), pastes == rule ? "Enter" : "Alt+Enter");
        if (item.IsSensitive)
        {
            var masked = Model.IsMasked(item);
            yield return Entry(Loc.S(masked ? "Show" : "Hide"), masked ? "\uE890" : "\uED1A", () => Model.ToggleReveal(item));
        }
        if (item.IsSnippet)
            yield return Entry(Loc.S("Edit"), "\uE70F", () => Host.History?.EditSnippet(item));
        if (item.Kind == ClipKind.Image && !item.Clip.LocalOnly)
            // Recognizes the text on this PC and copies it here only (DESIGN.md §7.1).
            yield return Entry(Loc.S("CopyText"), "\uE8D2", () => _ = Model.CopyTextAsync(item));
        if (Model.QrCodes.ContentOf(item.Clip) is { } code)
        {
            yield return Entry(Loc.S("QrCopy"), "\uED14", () => _ = Model.CopyQrCodeAsync(code));
            if (GroupRules.IsLink(code) && Format.Link(code) is { } page)
                yield return Entry(Loc.F("QrOpen", page.Host), "\uE8A7", () => Host.OpenUrl(page));
        }
        if (item.Color is { } color)
            yield return Submenu(Loc.S("CopyAs"), "\uE790", new[] { color.Hex, color.Rgb, color.Hsl }
                .Select(value => Entry(value, "", () => Host.History?.Take(item, rule, () => Model.CopyValueAsync(item, value)))));
        if (item.Link is { } link)
        {
            yield return Entry(Loc.S("OpenLink"), "\uE8A7", () => Host.OpenUrl(link));
            var targets = Model.OpenTargets.ToList();
            if (targets.Count > 0)
                yield return Submenu(Loc.S("OpenOn"), "\uE774", targets.Select(device =>
                    Entry(Model.DeviceNameOf(device.Id), "", () => _ = Model.OpenOnAsync(link.AbsoluteUri, device))));
        }
        foreach (var action in TextActions(item).Take(MaxTextActions))
            yield return action;
        if (!clip.IsCode && !item.Clip.LocalOnly && !Model.Settings.Paused && Model.OtherMembers.Any())
            yield return Submenu(Loc.S("Files_SendToDevice"), "\uE724", Model.OtherMembers.Select(peer =>
                Entry(Model.DeviceNameOf(peer.Id), "", () => Model.SendTo(item, peer.Id))));
        foreach (var (peer, sent) in item.Receipts)
            if (Model.CanRetryClip(sent, peer))
                yield return Entry(Loc.F("Clip_RetryTo", Model.DeviceNameOf(peer)), "", () => Model.RetryClip(sent));
        if (item.CanPin || item.Pinned)
            yield return Entry(Loc.S(item.Pinned ? "Unpin" : "Pin"), item.Pinned ? "\uE77A" : "\uE718", () => Model.TogglePin(item), "Ctrl+P");
        yield return Submenu(Loc.S("More"), "\uE712", More(item));
        yield return new MenuFlyoutSeparator();
        yield return Entry(Loc.S("DeleteEverywhere"), "\uE74D", () => Model.Delete(item), "Delete");
    }

    static IEnumerable<MenuFlyoutItemBase> More(ClipItem item)
    {
        yield return Entry(Loc.S("ViewLarge"), "\uE740", () => Host.History?.ViewLarge(item), "Space");
        if (item.Clip.HasFormats)
            yield return Entry(Loc.S("CopyPlain"), "\uE8D2", () => Host.History?.Choose(item, plain: true), "Shift+Enter");
        if (item.Link is not null && TextTools.CleanLink(item.Text) is { } clean)
            yield return Entry(Loc.S("CopyClean"), "\uE71B", () => Host.History?.Take(item, Model.Settings.PasteAfterChoosing, () => Model.CopyValueAsync(item, clean)));
        if (Model.QrText(item) is { } text)
            yield return Entry(Loc.S("ShowQr"), "\uED14", () => Host.ShowQr(text));
        // Folders and shortcuts are for pinned items (DESIGN.md §9.2, §9.5), and keywords for all that can be (§10.1).
        if (item.Pinned)
            yield return Submenu(Loc.S("FolderMove"), "\uE8DE", Folders(new[] { item }));
        if (item.CanPin)
            yield return Entry(Loc.S(item.Keywords.Length > 0 ? "KeywordsEdit" : "KeywordsAdd"), "\uE8EC", () => Host.History?.EditKeywords(item), "Ctrl+K");
        if (item.Pinned)
        {
            var keys = Host.Shortcuts.For(item);
            yield return Entry(Loc.S(keys is null ? "ShortcutSet" : "ShortcutChange"), "\uE765", () => Host.History?.SetShortcut(item), keys?.Short ?? "");
            if (keys is not null)
                yield return Entry(Loc.S("ShortcutRemove"), "", () => Host.History?.RemoveShortcut(item));
        }
        if (Model.CanSelect(item))
            yield return Entry(Loc.S("Select"), "\uE762", () => Host.History?.Pick(item));
        if (Model.Pieces(item) is { Count: > 1 } pieces)
            yield return Entry(Loc.F("SplitQueue", pieces.Count.ToString("N0", CultureInfo.CurrentUICulture)), "\uE8FD", () => Host.History?.Split(item));
        if (Host.History is { OffersAround: true })
            yield return Entry(Loc.S("ShowAround"), "\uE81C", () => Host.History?.ShowAround(item));
        if (Model.RecentCopies(item).Count == 0) yield break;
        yield return new MenuFlyoutSeparator();
        yield return Entry(Loc.S("TakeBack"), "\uE7A7", () => Model.TakeBack(item));
    }

    /// <summary>What can be done with the links, addresses, phone numbers and dates in a text (PROTOCOL.md §13.7). Only phones can
    /// call, so a number goes to one of them.</summary>
    static IEnumerable<MenuFlyoutItem> TextActions(ClipItem item)
    {
        if (item.Kind != ClipKind.Text || item.Clip.Clip.IsCode || Model.IsMasked(item)) yield break;
        var actions = TextTools.Actions(item.Text, DateOnly.FromDateTime(DateTime.Now));
        var numbers = actions.Count(a => a.Kind == "phone");
        foreach (var action in actions)
        {
            var value = action.Value;
            switch (action.Kind)
            {
                case "url" when Format.Link(value) is { } link:
                    yield return Entry(Loc.F("ActionOpen", link.Host), "\uE774", () => Host.OpenUrl(link));
                    break;
                case "email" when Uri.TryCreate("mailto:" + value.Replace("%", "%25"), UriKind.Absolute, out var mail):
                    yield return Entry(Loc.F("ActionEmail", value), "\uE715", () => Host.OpenUrl(mail));
                    break;
                case "address":
                    yield return Entry(Loc.S("ActionMaps"), "\uE707",
                        () => Host.OpenUrl(new Uri("https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(value))));
                    break;
                case "date" when CalendarEvent.From(value, item.Text) is { } e:
                    yield return Entry(Loc.F("ActionCalendar", Format.EventTime(e)), "\uE787", () => _ = AppModel.AddToCalendarAsync(e));
                    break;
                case "phone":
                    foreach (var phone in Model.OpenTargets.Where(m => m.Platform is "android" or "ios").ToList())
                        yield return Entry(Loc.F("ActionCallOn", Model.DeviceNameOf(phone.Id)) + (numbers > 1 ? " · " + value : ""), "\uE717",
                            () => _ = Model.OpenOnAsync("tel:" + value, phone));
                    break;
            }
        }
    }
}
