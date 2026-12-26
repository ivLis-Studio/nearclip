using System.Globalization;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>What the devices of the group get (DESIGN.md §9.12, PROTOCOL.md §14.5).</summary>
internal sealed partial class AppModel
{
    /// <summary>By device. One that is not in it gets everything.</summary>
    public Dictionary<string, DeviceRule> Rules { get; private set; } = [];

    public static bool IsComputer(string platform) => platform is not ("ios" or "android");

    /// <summary>"Links · Weekdays 09:00–18:00", or null when the device gets everything.</summary>
    public string? RuleText(string device, string platform) =>
        RuleSummary.Of(Rules.GetValueOrDefault(device), IsComputer(platform), Loc.S, CultureInfo.CurrentUICulture, Format.Regional);

    /// <summary>Names of the devices that do not keep to rules because their Nearclip is older; null when all do.</summary>
    public string? DevicesWithoutRules => OlderDevices(NearclipNode.RulesVersion);

    /// <summary>The names of the other devices with a Nearclip from before this version; null: there are none.</summary>
    public string? OlderDevices(string version)
    {
        var names = OtherMembers.Where(m => GroupRules.IsOlder(m.App, version)).Select(m => DeviceNameOf(m.Id)).ToList();
        return names.Count == 0 ? null : string.Join(", ", names);
    }
}
