using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Nearclip.App.Platform;

/// <summary>Reads Windows Defender Firewall rules (HNetCfg.FwPolicy2) to tell whether other devices can reach this PC.
/// The firewall's COM interfaces are called through their vtables (netfw.h), without built-in COM interop or
/// <c>dynamic</c>: the trimmed Store edition has neither.</summary>
internal static unsafe class Firewall
{
    public enum State { Allowed, Blocked, NotAllowedYet, Off, Unknown }

    public sealed record Status(State State, bool PublicNetwork);

    /// <summary>Card description for the current state (onboarding and Settings › Devices).</summary>
    public static string Describe(Status s) => s.State switch
    {
        State.Allowed or State.Off => Nearclip.App.Model.Loc.S("Firewall_AllowedBody"),
        State.Blocked => Nearclip.App.Model.Loc.S("Firewall_BlockedBody"),
        State.NotAllowedYet when s.PublicNetwork => Nearclip.App.Model.Loc.S("Firewall_PublicBody"),
        _ => Nearclip.App.Model.Loc.S("Firewall_Body"),
    };

    public static Status Check(string exePath)
    {
        var com = CoInitializeEx(IntPtr.Zero, 0); // COINIT_MULTITHREADED
        IntPtr policy = 0, rules = 0, unknown = 0, items = 0;
        try
        {
            var clsid = new Guid("E2B3C97F-6AE1-41AC-817A-F6F92166D7DD"); // NetFwPolicy2
            var iid = new Guid("98325047-C671-4174-8D81-DEFCD3F03186"); // INetFwPolicy2
            Hr(CoCreateInstance(&clsid, IntPtr.Zero, 0x17, &iid, &policy));
            int profiles;
            Hr(((delegate* unmanaged<IntPtr, int*, int>)Slot(policy, 7))(policy, &profiles)); // get_CurrentProfileTypes
            var isPublic = (profiles & 4) != 0;
            var enabled = false;
            foreach (var p in new[] { 1, 2, 4 })
            {
                short on = 0;
                if ((profiles & p) == 0) continue;
                Hr(((delegate* unmanaged<IntPtr, int, short*, int>)Slot(policy, 8))(policy, p, &on)); // get_FirewallEnabled
                if (on != 0) enabled = true;
            }
            if (!enabled) return new(State.Off, isPublic);
            Hr(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(policy, 18))(policy, &rules)); // get_Rules
            Hr(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(rules, 11))(rules, &unknown)); // INetFwRules.get__NewEnum
            var enumIid = new Guid("00020404-0000-0000-C000-000000000046"); // IEnumVARIANT
            Hr(QueryInterface(unknown, &enumIid, &items));
            var ruleIid = new Guid("AF230D27-BABA-4E42-ACED-F524F22CFCE2"); // INetFwRule
            var target = Path.GetFullPath(exePath);
            bool allow = false, block = false;
            var variant = stackalloc byte[24]; // a VARIANT: vt at 0, the interface pointer at 8
            while (true)
            {
                new Span<byte>(variant, 24).Clear();
                uint fetched = 0;
                var hr = ((delegate* unmanaged<IntPtr, uint, byte*, uint*, int>)Slot(items, 3))(items, 1, variant, &fetched); // Next
                if (hr < 0 || fetched == 0) break;
                IntPtr rule = 0;
                try
                {
                    var vt = *(ushort*)variant;
                    var obj = *(IntPtr*)(variant + 8);
                    if (vt is not (9 or 13) || obj == 0 || QueryInterface(obj, &ruleIid, &rule) < 0) continue; // VT_DISPATCH, VT_UNKNOWN
                    var app = GetString(rule, 11); // get_ApplicationName
                    if (string.IsNullOrEmpty(app) || !string.Equals(Path.GetFullPath(app), target, StringComparison.OrdinalIgnoreCase)) continue;
                    short ruleOn = 0;
                    int direction = 0, ruleProfiles = 0, action = 0;
                    Hr(((delegate* unmanaged<IntPtr, short*, int>)Slot(rule, 33))(rule, &ruleOn)); // get_Enabled
                    Hr(((delegate* unmanaged<IntPtr, int*, int>)Slot(rule, 27))(rule, &direction)); // get_Direction
                    Hr(((delegate* unmanaged<IntPtr, int*, int>)Slot(rule, 37))(rule, &ruleProfiles)); // get_Profiles
                    Hr(((delegate* unmanaged<IntPtr, int*, int>)Slot(rule, 41))(rule, &action)); // get_Action
                    if (ruleOn == 0 || direction != 1 || (ruleProfiles & profiles) == 0) continue;
                    if (action == 1) allow = true; else block = true;
                }
                finally
                {
                    if (rule != 0) Release(rule);
                    VariantClear(variant);
                }
            }
            return new(block ? State.Blocked : allow ? State.Allowed : State.NotAllowedYet, isPublic);
        }
        catch (Exception e)
        {
            Log.Write("firewall check failed: " + e.Message);
            return new(State.Unknown, false);
        }
        finally
        {
            foreach (var p in new[] { items, unknown, rules, policy })
                if (p != 0) Release(p);
            if (com >= 0) CoUninitialize();
        }
    }

    static void* Slot(IntPtr obj, int index) => (*(void***)obj)[index];

    static int QueryInterface(IntPtr obj, Guid* iid, IntPtr* result) =>
        ((delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)Slot(obj, 0))(obj, iid, result);

    static void Release(IntPtr obj) => ((delegate* unmanaged<IntPtr, uint>)Slot(obj, 2))(obj);

    static string? GetString(IntPtr obj, int index)
    {
        IntPtr bstr = 0;
        Hr(((delegate* unmanaged<IntPtr, IntPtr*, int>)Slot(obj, index))(obj, &bstr));
        if (bstr == 0) return null;
        try { return Marshal.PtrToStringBSTR(bstr); }
        finally { Marshal.FreeBSTR(bstr); }
    }

    static void Hr(int hr)
    {
        if (hr < 0) throw new COMException("HRESULT 0x" + hr.ToString("X8"), hr);
    }

    [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, uint coInit);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("ole32.dll")] static extern int CoCreateInstance(Guid* clsid, IntPtr outer, uint context, Guid* iid, IntPtr* result);
    [DllImport("oleaut32.dll")] static extern int VariantClear(void* variant);

    /// <summary>Asks for elevation (UAC) and adds an inbound allow rule for this program on every network profile,
    /// replacing block rules Windows created when the firewall prompt was dismissed.</summary>
    public static bool RequestAllow(string exePath)
    {
        try
        {
            var quoted = "\"" + exePath + "\"";
            var args = $"/c netsh advfirewall firewall delete rule name=all program={quoted} >nul & " +
                       $"netsh advfirewall firewall add rule name=\"Nearclip\" dir=in action=allow program={quoted} enable=yes profile=any protocol=tcp";
            var p = Process.Start(new ProcessStartInfo("cmd.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit(20000);
            return p?.ExitCode == 0;
        }
        catch (Exception e)
        {
            Log.Write("firewall allow cancelled: " + e.Message);
            return false;
        }
    }
}
