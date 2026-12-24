using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>What each device of the group gets (PROTOCOL.md §14.5).</summary>
public sealed partial class NearclipNode
{
    /// <summary>The first version that keeps to rules.</summary>
    public const string RulesVersion = "1.7.0";
    /// <summary>Minutes added at both ends of this device's own hours: the clocks of two devices differ a little.</summary>
    const int RuleSlack = 2;

    /// <summary>The rules of the group. A device that got everything back is in it with an empty one.</summary>
    public IReadOnlyList<RuleItem> Rules => Q.Invoke(RuleList);

    /// <summary>What a device gets. Null: everything.</summary>
    public DeviceRule? RuleFor(string device) => Q.Invoke(() => RuleOf(Ids.Norm(device)));

    /// <summary>Sets what a device of the group gets, this one included. Every device keeps to it. Null: everything.</summary>
    public void SetRule(string device, DeviceRule? rule) => Q.Post(() =>
    {
        var id = Ids.Norm(device);
        if (!IsActive(id) || GroupRules.CleanRule(rule ?? new DeviceRule()) is not { } clean || clean == (RuleOf(id) ?? new DeviceRule())) return;
        KeepRules([new RuleItem(id, TimeOfChange(_store.State.Rules.GetValueOrDefault(id)?.Ts ?? 0), clean)], null);
    });

    List<RuleItem> RuleList() => _store.State.Rules.Values.OrderBy(r => r.Device, StringComparer.Ordinal).ToList();

    DeviceRule? RuleOf(string device) => _store.State.Rules.GetValueOrDefault(device) is { Rule: { IsEmpty: false } rule } ? rule : null;

    bool IsActive(string device) => _store.Members.GetValueOrDefault(device) is { Removed: false };

    void KeepRules(IReadOnlyList<RuleItem> items, PeerSession? from)
    {
        foreach (var item in items) _store.State.Rules[item.Device] = item;
        // What this device left out because of its old rule may be welcome now.
        if (items.Any(i => i.Device == DeviceId)) _declined.Clear();
        _store.SaveSoon();
        Emit(new NodeEvent.RulesChanged(RuleList()));
        foreach (var s in _online.Values.ToList())
            if (s != from && s.IsMember && s.SupportsRules) s.SendJson(WireJson.Rules(items));
    }

    /// <summary>Rules of devices that are not in the group any more are dropped.</summary>
    void DropRules()
    {
        var gone = _store.State.Rules.Keys.Where(id => !IsActive(id)).ToList();
        if (gone.Count == 0) return;
        foreach (var id in gone) _store.State.Rules.Remove(id);
        _store.SaveSoon();
        Emit(new NodeEvent.RulesChanged(RuleList()));
    }

    /// <summary>All rules, right after the welcome and before the inventory.</summary>
    void SendRules(PeerSession s)
    {
        if (s.SupportsRules && _store.State.Rules.Count > 0) s.SendJson(WireJson.Rules(RuleList()));
    }

    void HandleRules(JsonElement o, PeerSession s)
    {
        if (!s.SupportsRules || !IsRegistered(s)) return;
        var newer = new Dictionary<string, RuleItem>();
        foreach (var item in Arr(o, "items").Take(PendingLimit))
        {
            if (item.ValueKind != JsonValueKind.Object || !Guid.TryParseExact(Str(item, "device"), "D", out var guid) ||
                ChangeTime(item, "ts") is not { } ts || GroupRules.CleanRule(item) is not { } rule) continue;
            var given = new RuleItem(guid.ToString("D"), ts, rule);
            if (IsActive(given.Device) && GroupRules.Wins(given, newer.GetValueOrDefault(given.Device) ?? _store.State.Rules.GetValueOrDefault(given.Device)))
                newer[given.Device] = given;
        }
        if (newer.Count > 0) KeepRules(newer.Values.ToList(), s);
    }

    /// <summary>Whether a device gets something of this kind that was copied at <paramref name="copied"/> in this device's clock. The
    /// answer stays the same later, so what was copied outside the hours never follows.</summary>
    bool RuleAllows(string device, RuleKind kind, long copied, int slack = 0)
    {
        if (RuleOf(device) is not { } rule) return true;
        var ms = Math.Clamp(copied, 0, Now());
        var local = _o.LocalTime?.Invoke(ms) ?? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        return GroupRules.Allows(rule, kind, local.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)local.DayOfWeek, local.Hour * 60 + local.Minute, slack);
    }

    /// <summary>The same for a clip. What was sent to this device by hand goes there anyway, and snippets are not copied, so only
    /// their kind counts.</summary>
    bool RuleAllows(string device, Clip c, long copied, int slack = 0) =>
        RuleOf(device) is not { } rule || c.IsByHandFor(device) ||
        (c.IsSnippet ? rule.Takes(GroupRules.KindOf(c)) : RuleAllows(device, GroupRules.KindOf(c), copied, slack));
}
