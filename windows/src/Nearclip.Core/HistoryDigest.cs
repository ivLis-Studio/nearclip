namespace Nearclip.Core;

/// <summary>A day of a history as devices compare it: how many clips it has, and a digest of their ids.</summary>
public sealed record DayDigest(long Day, int Count, string Digest);

/// <summary>What a device says about its history (PROTOCOL.md §16.3; reference: digests in spec/devices.py, vectors: spec/devices.json).</summary>
public static class HistoryDigest
{
    /// <summary>The day of a clip by its time at the origin, which is the same everywhere.</summary>
    public static long DayOf(long ts) => ts >= 0 ? ts / Wire.DayMs : (ts + 1) / Wire.DayMs - 1;

    /// <summary>The days that have clips, the newest first, and one value for all of it.</summary>
    public static (string All, IReadOnlyList<DayDigest> Days) Of(IEnumerable<(string Id, long Ts)> clips)
    {
        var days = clips.GroupBy(c => DayOf(c.Ts), c => c.Id).OrderByDescending(day => day.Key)
            .Select(day => new DayDigest(day.Key, day.Count(), Short(day.Order(StringComparer.Ordinal)))).ToList();
        return (Short(days.Select(d => FormattableString.Invariant($"{d.Day} {d.Digest}"))), days);
    }

    static string Short(IEnumerable<string> lines) => Hex.Encode(NcCrypto.Sha256(Utf8.Bytes(string.Join('\n', lines))))[..16];
}
