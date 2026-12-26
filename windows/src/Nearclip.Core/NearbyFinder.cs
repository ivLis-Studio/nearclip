namespace Nearclip.Core;

/// <summary>Which of the devices that Bluetooth finds is which member, and so which one to connect to (PROTOCOL.md §16.10). Not every system has a place for the tag: who such a device is shows when it is
/// connected.</summary>
/// <typeparam name="TDevice">How the system tells devices apart. A phone gets another address every few minutes, so it counts only for a while.</typeparam>
public sealed class NearbyFinder<TDevice> where TDevice : notnull
{
    /// <summary>The tag can come a little later than the service: most systems put it into what a device answers when it is asked. One that is there is heard again within this time.</summary>
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(3);
    static readonly TimeSpan Memory = TimeSpan.FromSeconds(30);

    /// <param name="Member">Null without a tag, and when nobody has that one.</param>
    /// <param name="Called">When somebody wanted to connect to it the last time.</param>
    sealed record Sighting(Guid Service, string? Tag, string? Member, TimeSpan First, TimeSpan Last, TimeSpan Called = default);

    readonly Dictionary<TDevice, Sighting> _seen = [];
    int _turn;

    /// <summary>Something was received from a device.</summary>
    /// <param name="services">The services it offers.</param>
    /// <param name="serviceData">What stands next to a service: its UUID with the last byte first, then the data.</param>
    /// <param name="name">Apple devices have no other place for the tag.</param>
    /// <param name="now">By <see cref="Clock.Running"/>.</param>
    /// <returns>The member that it is, or can be. Null: it is none, or nobody knows yet.</returns>
    public string? Note(NearbyPlan plan, TDevice device, IEnumerable<Guid> services, IEnumerable<byte[]> serviceData, string name, TimeSpan now)
    {
        lock (_seen)
        {
            foreach (var old in _seen.Where(s => now - s.Value.Last > Memory).Select(s => s.Key).ToList()) _seen.Remove(old);
            var known = _seen.GetValueOrDefault(device);
            var (service, tag) = (services.Where(plan.Members.ContainsKey).Select(s => (Guid?)s).FirstOrDefault(), (string?)null);
            foreach (var data in serviceData)
                if (data.Length >= 20 && new Guid([.. data[..16].Reverse()], bigEndian: true) is var of && plan.Members.ContainsKey(of)) (service, tag) = (of, Hex.Encode(data.AsSpan(16, 4)));
            if ((service ?? known?.Service) is not { } offered || !plan.Members.TryGetValue(offered, out var members)) return null;
            if (known?.Service != offered) known = null;
            tag ??= known?.Tag ?? (name.Length == 8 && name.All(char.IsAsciiHexDigit) ? name.ToLowerInvariant() : null);
            // One with a tag that nobody has is a device of the group that this one has not heard of yet.
            var member = tag is null ? null : members.GetValueOrDefault(tag);
            _seen[device] = (known ?? new(offered, tag, member, now, now)) with { Tag = tag, Member = member, Last = now };
            if (tag is not null || known is null || now - known.First < Patience || !CanBeMissing(plan)) return member;
            // It can be any member that nobody has seen. They take turns, so that the engine calls for all of them.
            var unseen = plan.Missing.Except(_seen.Values.Select(s => s.Member)).Order(StringComparer.Ordinal).ToList();
            return unseen.Count == 0 ? null : unseen[_turn = (_turn + 1) % unseen.Count];
        }
    }

    /// <summary>A device was connected and has said who it is. That counts like a tag.</summary>
    public void Met(NearbyPlan plan, TDevice device, string member)
    {
        lock (_seen)
            if (_seen.GetValueOrDefault(device) is { Tag: null } known && plan.Members.TryGetValue(known.Service, out var members) && members.FirstOrDefault(m => m.Value == member).Key is { } tag)
                _seen[device] = known with { Tag = tag, Member = member };
    }

    /// <summary>The device to connect to for a member, and the service that it offers.</summary>
    public (TDevice Device, Guid Service)? Find(NearbyPlan plan, string member, TimeSpan now)
    {
        lock (_seen)
        {
            var there = _seen.Where(s => now - s.Value.Last <= Memory).OrderByDescending(s => s.Value.Last).ToList();
            // Those without a tag take turns too: the last one may have been somebody else, or it did not answer.
            var nameless = there.Where(s => s.Value.Tag is null && now - s.Value.First >= Patience && CanBeMissing(plan)).OrderBy(s => s.Value.Called);
            if (there.Where(s => s.Value.Member == member).Concat(nameless).Select(s => ((TDevice, Sighting)?)(s.Key, s.Value)).FirstOrDefault() is not var (device, seen)) return null;
            _seen[device] = seen with { Called = now };
            return (device, seen.Service);
        }
    }

    /// <summary>Whether one without a tag can be a member that is missing. When there are not more of them than members that are connected over Bluetooth and not seen by their tag, it is one of those:
    /// its address has changed, or it was the one that has called. A second connection to it would disturb the first one.</summary>
    bool CanBeMissing(NearbyPlan plan)
    {
        var last = _seen.Values.Max(s => s.Last);
        var there = _seen.Values.Where(s => last - s.Last < Patience).ToList();
        return there.Count(s => s.Tag is null) > plan.Near.Count(id => there.All(s => s.Member != id));
    }
}
