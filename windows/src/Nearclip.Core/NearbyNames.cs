namespace Nearclip.Core;

/// <summary>What devices call themselves over Bluetooth (PROTOCOL.md §16.10; reference: spec/devices.py, vectors: spec/devices.json). It changes every day of UTC, so that
/// nobody can follow a device by it.</summary>
public static class NearbyNames
{
    /// <summary>The UUID of the service that the devices of a group offer on a day.</summary>
    public static string Service(byte[] groupKey, long day)
    {
        var id = NcCrypto.Derive(groupKey, FormattableString.Invariant($"nearby-{day}"), 16);
        id[6] = (byte)(id[6] & 0x0F | 0x40);
        id[8] = (byte)(id[8] & 0x3F | 0x80);
        return new Guid(id, bigEndian: true).ToString("D");
    }

    /// <summary>What a device adds to it, so that the others know which one it is.</summary>
    public static string Tag(byte[] groupKey, long day, string device) => Hex.Encode(NcCrypto.Derive(groupKey, FormattableString.Invariant($"nearby-{day}-{device}"), 4));
}

/// <summary>What a device does over Bluetooth at the moment (PROTOCOL.md §16.10).</summary>
/// <param name="Service">The service it offers today.</param>
/// <param name="Tag">Says which device it is.</param>
/// <param name="Members">The services of yesterday, today and tomorrow, each with the members by their tags: the clocks of two devices can be on different days.</param>
/// <param name="Missing">The members that are not connected in any way. As long as there is one, it is worth looking.</param>
/// <param name="Near">The members that are connected over Bluetooth.</param>
public sealed record NearbyPlan(Guid Service, string Tag, IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, string>> Members, IReadOnlySet<string> Missing, IReadOnlySet<string> Near)
{
    internal static NearbyPlan For(byte[] groupKey, long now, string device, IReadOnlyCollection<string> others, IReadOnlySet<string> missing, IReadOnlySet<string> near)
    {
        var today = HistoryDigest.DayOf(now);
        Guid Service(long day) => Guid.Parse(NearbyNames.Service(groupKey, day));
        IReadOnlyDictionary<string, string> Tags(long day) => others.GroupBy(id => NearbyNames.Tag(groupKey, day, id)).ToDictionary(same => same.Key, same => same.First());
        return new(Service(today), NearbyNames.Tag(groupKey, today, device), new[] { today - 1, today, today + 1 }.ToDictionary(Service, Tags), missing, near);
    }
}
