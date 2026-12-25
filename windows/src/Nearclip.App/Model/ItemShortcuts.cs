using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Shortcuts of pinned items (DESIGN.md §9.2). They belong to this PC and last as long as the item is pinned.</summary>
internal sealed class ItemShortcuts(AppSettings settings, HotKeyService keys)
{
    /// <summary>An edited snippet comes from another device as a new item, and the old one goes. When the old one goes first, its shortcut
    /// waits this long.</summary>
    const long KeepMs = 7 * Wire.DayMs;

    /// <summary>The number each shortcut is registered under.</summary>
    readonly Dictionary<string, int> _numbers = [];
    int _next = HotKeyService.Items;

    Dictionary<string, ItemShortcut> All => settings.ItemShortcuts;

    public HotKey? For(ClipItem item)
    {
        foreach (var id in item.Ids)
            if (All.TryGetValue(id, out var shortcut)) return shortcut.Keys;
        return null;
    }

    /// <summary>The clip whose shortcut was pressed.</summary>
    public string? ClipOf(int number) => _numbers.FirstOrDefault(n => n.Value == number).Key;

    public bool IsUsed(HotKey shortcut, ClipItem? except = null) =>
        All.Any(s => s.Value is { MissingSince: 0 } other && other.Keys == shortcut && except?.Ids.Contains(s.Key) != true);

    /// <summary>False: Windows did not take the keys.</summary>
    public bool Set(ClipItem item, HotKey shortcut)
    {
        Remove(item);
        // One that waits for an item that may never come gives way.
        foreach (var id in All.Where(s => s.Value.Keys == shortcut).Select(s => s.Key).ToList()) Drop(id);
        All[item.Id] = new ItemShortcut(shortcut);
        settings.Save();
        return Register(item.Id, shortcut);
    }

    public void Remove(ClipItem item)
    {
        var known = item.Ids.Where(All.ContainsKey).ToList();
        foreach (var id in known) Drop(id);
        if (known.Count > 0) settings.Save();
    }

    /// <summary>Follows the history: edits (PROTOCOL.md §14.1), items that are no longer pinned, and items that disappeared.</summary>
    public void Follow(IReadOnlyCollection<StoredClip> history, long now)
    {
        if (All.Count == 0) return;
        var clips = history.ToDictionary(c => c.Id);
        var changed = false;
        foreach (var edited in history.Where(c => c.Clip.Replaces is not null))
            if (All.TryGetValue(edited.Clip.Replaces!, out var shortcut))
            {
                Drop(edited.Clip.Replaces!);
                All.TryAdd(edited.Id, shortcut with { MissingSince = 0 });
                changed = true;
            }
        foreach (var (id, shortcut) in All.ToList())
        {
            var missing = clips.TryGetValue(id, out var clip) ? 0 : shortcut.MissingSince > 0 ? shortcut.MissingSince : now;
            if (clip is { Pinned: false } || (missing > 0 && now - missing > KeepMs))
            {
                Drop(id);
                changed = true;
                continue;
            }
            if (missing != shortcut.MissingSince)
            {
                All[id] = shortcut with { MissingSince = missing };
                changed = true;
            }
            if (missing > 0) Unregister(id);
            else if (!_numbers.ContainsKey(id)) Register(id, shortcut.Keys);
        }
        if (changed) settings.Save();
    }

    void Drop(string id)
    {
        Unregister(id);
        All.Remove(id);
    }

    bool Register(string id, HotKey shortcut)
    {
        // Kept also when another program has the keys at the moment: it is tried again the next time Nearclip starts.
        var number = _numbers[id] = _next++;
        return keys.Register(number, shortcut);
    }

    void Unregister(string id)
    {
        if (_numbers.Remove(id, out var number)) keys.Unregister(number);
    }
}
