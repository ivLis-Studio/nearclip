using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>Folders that fill themselves (PROTOCOL.md §16.4). Every device keeps the rules, and the one on which something is copied applies them.</summary>
public sealed partial class NearclipNode
{
    /// <summary>The first version that knows them.</summary>
    public const string FolderRulesVersion = "1.9.0";

    /// <summary>The rules in the order in which they were made.</summary>
    public IReadOnlyList<FolderRule> FolderRules => Q.Invoke(FolderRuleList);

    /// <summary>And the deleted ones that are still kept, as the other devices hear of them.</summary>
    public IReadOnlyList<FolderRule> KeptFolderRules => Q.Invoke(() => _store.State.FolderRules.Values.OrderBy(r => r.Id, StringComparer.Ordinal).ToList());

    List<FolderRule> FolderRuleList() => _store.State.FolderRules.Values.Where(r => !r.IsDeleted).OrderBy(r => r.At).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();

    /// <summary>Adds a rule or changes the one with its id, on all devices. Without a folder it is deleted, and what is in the folder stays there. False: it names nothing that has to
    /// fit, or there are too many.</summary>
    public bool SetFolderRule(FolderRule rule) => Q.Invoke(() =>
    {
        if (AutoFolders.Clean(rule) is not { } clean) return false;
        var known = _store.State.FolderRules.GetValueOrDefault(clean.Id);
        if (clean is { IsDeleted: false, At: 0 }) clean = clean with { At = known is { At: > 0 } ? known.At : Now() };
        if (known is null ? clean.IsDeleted : AutoFolders.Key(clean) == AutoFolders.Key(known) && clean.At == known.At) return true;
        return KeepFolderRules([clean with { Ts = TimeOfChange(known?.Ts ?? 0) }], null);
    });

    /// <summary>Keeps the rules that win over what is known of them and passes them on. False: there was none.</summary>
    bool KeepFolderRules(IEnumerable<FolderRule> items, PeerSession? from)
    {
        var rules = _store.State.FolderRules;
        var kept = new List<FolderRule>();
        foreach (var item in items)
        {
            if (!AutoFolders.Wins(item, rules.GetValueOrDefault(item.Id))) continue;
            if (!rules.ContainsKey(item.Id) && rules.Count >= AutoFolders.MostRules)
            {
                // The deletion of longest ago makes room.
                if (rules.Values.Where(r => r.IsDeleted).MinBy(r => r.Ts) is not { } oldest) continue;
                rules.Remove(oldest.Id);
            }
            rules[item.Id] = item;
            kept.Add(item);
        }
        if (kept.Count == 0) return false;
        _store.SaveSoon();
        Emit(new NodeEvent.FolderRulesChanged(FolderRuleList()));
        foreach (var s in _online.Values.ToList())
            if (s != from && s.IsMember && s.SupportsFolderRules) s.SendJson(WireJson.FolderRules(kept));
        return true;
    }

    /// <summary>All of them, right after what each device gets (§14.5).</summary>
    void SendFolderRules(PeerSession s)
    {
        if (s.SupportsFolderRules && _store.State.FolderRules.Count > 0) s.SendJson(WireJson.FolderRules(_store.State.FolderRules.Values));
    }

    void HandleFolderRules(JsonElement o, PeerSession s)
    {
        if (s.SupportsFolderRules && IsRegistered(s))
            KeepFolderRules(Arr(o, "items").Take(PendingLimit).Where(x => x.ValueKind == JsonValueKind.Object).Select(AutoFolders.Read).OfType<FolderRule>().Where(r => r.Ts > 0), s);
    }

    /// <summary>A deleted rule is remembered for a year, so that no device that was away brings it back.</summary>
    void PruneFolderRules(long now)
    {
        foreach (var r in _store.State.FolderRules.Values.Where(r => r.IsDeleted && r.Ts < now - Wire.KeptMs).ToList())
        {
            _store.State.FolderRules.Remove(r.Id);
            _store.SaveSoon();
        }
    }

    // ================================================================ applying them

    /// <summary>Codes, sensitive text and snippets are left alone, and so is what never leaves this device.</summary>
    static bool IsSortable(StoredClip sc) => sc.Clip.IsPinnable && !sc.Clip.IsSnippet && !sc.LocalOnly;

    /// <summary>What was just copied here, pinned and in the folder of the rule it follows. It goes to the other devices like that.</summary>
    StoredClip SortNew(StoredClip sc) => IsSortable(sc) && AutoFolders.Choose(FolderRuleList(), new SortedItem(sc)) is { } rule
        ? sc with { Pinned = true, PinTs = sc.ReceivedAt, Folder = rule.Folder, FolderTs = sc.ReceivedAt } : sc;

    /// <summary>The same when more is known of a clip from here, the text in an image or the title of a link. Not when its pin or its folder was changed since it was copied.</summary>
    void SortAgain(StoredClip sc)
    {
        if (sc.Clip.Src != DeviceId || sc.RestoredAt is not null || !IsSortable(sc) || (sc.PinTs != 0 && sc.PinTs != sc.ReceivedAt) || (sc.FolderTs != 0 && sc.FolderTs != sc.ReceivedAt)) return;
        if (AutoFolders.Choose(FolderRuleList(), new SortedItem(sc)) is { } rule && (!sc.Pinned || sc.Folder != rule.Folder)) ChangePin(sc, true, rule.Folder);
    }

    /// <summary>The items that a rule would put into its folder, also one that is not saved yet: they follow it and never were in a folder. It looks at the whole history, so not on
    /// the thread of the interface.</summary>
    public IReadOnlyList<string> ItemsFor(FolderRule rule)
    {
        if (AutoFolders.Clean(rule) is not { IsDeleted: false } clean) return [];
        var (rules, history) = Q.Invoke(() => (FolderRuleList().Where(r => r.Id != clean.Id).Append(clean).ToList(), _store.History.ToList()));
        return history.AsParallel().AsOrdered().Where(sc => sc.FolderTs == 0 && IsSortable(sc) && new SortedItem(sc) is var item && AutoFolders.Fits(clean, item) &&
            AutoFolders.Choose(rules, item)?.Id == clean.Id).Select(sc => sc.Id).ToList();
    }

    /// <summary>Applies a rule to what is there already (<see cref="ItemsFor"/>). Returns how many items went into its folder.</summary>
    public int SortHistory(string id)
    {
        if (FolderRules.FirstOrDefault(r => r.Id == Ids.Norm(id)) is not { } rule) return 0;
        var items = ItemsFor(rule);
        // In portions, so that other things can be done in between.
        foreach (var some in items.Chunk(50))
            Q.Post(() =>
            {
                foreach (var item in some)
                    if (_store.Get(item) is { FolderTs: 0 } sc) ChangePin(sc, true, rule.Folder);
            });
        return items.Count;
    }
}
