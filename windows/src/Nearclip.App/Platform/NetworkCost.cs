using Windows.Networking.Connectivity;

namespace Nearclip.App.Platform;

/// <summary>Whether this PC is on a hotspot or another metered connection (PROTOCOL.md §14.6).</summary>
internal static class NetworkCost
{
    /// <summary>Reports it now and when it may have changed, on a background thread. Windows also says so when only the setting "Metered
    /// connection" was switched.</summary>
    public static void Watch(Action<bool> report) => Task.Run(() =>
    {
        try
        {
            NetworkInformation.NetworkStatusChanged += _ => report(IsMetered());
            report(IsMetered());
        }
        catch (Exception e) { Log.Write("network cost unavailable: " + e.Message); }
    });

    /// <summary>What Windows cannot tell, such as for some VPNs, counts as an ordinary connection: files would wait there for a Wi-Fi
    /// that is in use already.</summary>
    static bool IsMetered()
    {
        try { return NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost().NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable; }
        catch (Exception e)
        {
            Log.Write("network cost unavailable: " + e.Message);
            return false;
        }
    }
}
