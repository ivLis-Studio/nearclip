namespace Nearclip.Core;

/// <summary>Finds settings of the app (DESIGN.md §12.2). Words and letters are compared as in the search of the history (PROTOCOL.md §15.4).</summary>
public static class SettingsSearch
{
    /// <summary>The settings with this name first, then those that are about it, both in the order they stand in.</summary>
    /// <param name="others">What else a setting is found by.</param>
    public static List<T> Find<T>(string text, IEnumerable<T> settings, Func<T, string> name, Func<T, IEnumerable<string>> others)
    {
        var query = new SearchQuery(text);
        return settings.Select(setting => (Setting: setting, Rank: Rank(setting))).Where(found => found.Rank is not null).OrderBy(found => found.Rank).Select(found => found.Setting).ToList();

        int? Rank(T setting) => Fits([name(setting)]) ? 0 : Fits([name(setting), .. others(setting)]) ? 1 : null;
        bool Fits(IEnumerable<string> fields) => query.Rank([], fields.Select(Search.Compose).ToList()) is not null;
    }
}
