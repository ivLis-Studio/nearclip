using System.Net.NetworkInformation;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Most urgent first: red, amber, amber for an update, green.</summary>
internal enum CheckTone { Problem, Hint, Update, Good }

internal enum CheckFix { None, Resume, OpenNetworkSettings, AllowFirewall, TurnOnRemote, Pair }

/// <summary>One line of the connection check, with at most one button (DESIGN.md §8.7).</summary>
internal sealed record CheckFinding(CheckTone Tone, string Title, string Detail = "", CheckFix Fix = CheckFix.None);

internal sealed partial class AppModel
{
    /// <summary>Dials every device and says why one is not connected, most urgent first.</summary>
    public async Task<IReadOnlyList<CheckFinding>> CheckConnectionAsync()
    {
        if (Settings.Paused) return [new(CheckTone.Problem, Loc.S("CheckPaused"), Fix: CheckFix.Resume)];
        var online = Task.Run(() => NetworkInterface.GetIsNetworkAvailable() && LocalAddresses.Ipv4().Count > 0);
        var firewall = Task.Run(() => Firewall.Check(Startup.ExePath));
        var states = await _node.CheckConnectionsAsync();
        Refresh();
        if (!await online) return [new(CheckTone.Problem, Loc.S("CheckNoNetwork"), Fix: CheckFix.OpenNetworkSettings)];
        var findings = new List<CheckFinding>();
        if ((await firewall).State is Firewall.State.Blocked or Firewall.State.NotAllowedYet)
            findings.Add(new(CheckTone.Problem, Loc.S("CheckFirewall"), Fix: CheckFix.AllowFirewall));
        foreach (var member in OtherMembers)
        {
            if (states.FirstOrDefault(s => s.Id == member.Id) is not { } state) continue;
            findings.Add(Finding(state.State, member));
            if (member.HasOlderAppThan(AppHost.AppVersion))
                findings.Add(new(CheckTone.Update, Loc.F("CheckOldVersion", DeviceNameOf(member.Id), member.App!), Loc.S("CheckOldVersionInfo")));
        }
        return findings.OrderBy(f => f.Tone).ToList();
    }

    CheckFinding Finding(MemberState state, MemberRecord member)
    {
        var name = DeviceNameOf(member.Id);
        switch (state)
        {
            case MemberState.Connected:
                return new(CheckTone.Good, name, ConnectionText(member.Id));
            case MemberState.Waiting:
                return new(CheckTone.Hint, Loc.F("Pair_MergeWaiting", name));
            case MemberState.Pairing:
                return new(CheckTone.Problem, Loc.F("CheckRepair", name), Loc.S("CheckRepairInfo"), CheckFix.Pair);
            case MemberState.Blocked:
                return new(CheckTone.Problem, Loc.F("CheckUnreachable", name), Loc.S("CheckUnreachableInfo"));
            default:
                var remote = RemoteAvailable && !Settings.RemoteEnabled;
                return new(CheckTone.Hint, Loc.F("CheckNotFound", name), Loc.S("CheckNotFoundInfo") + (remote ? " " + Loc.S("CheckNotFoundRemote") : ""),
                    remote ? CheckFix.TurnOnRemote : CheckFix.None);
        }
    }
}
