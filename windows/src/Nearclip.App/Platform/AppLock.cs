using Windows.Security.Credentials.UI;

namespace Nearclip.App.Platform;

/// <summary>Windows Hello for App lock (DESIGN.md §7.3).</summary>
internal static class AppLock
{
    /// <summary>Whether Windows Hello (face, fingerprint or PIN) is set up on this PC.</summary>
    public static async Task<bool> IsAvailableAsync()
    {
        try { return await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available; }
        catch (Exception e)
        {
            Log.Write("windows hello unavailable: " + e.Message);
            return false;
        }
    }

    /// <summary>Asks for Windows Hello, with the prompt owned by <paramref name="hwnd"/>.</summary>
    public static async Task<bool> VerifyAsync(IntPtr hwnd, string message)
    {
        try
        {
            var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(hwnd, message);
            return result == UserConsentVerificationResult.Verified;
        }
        catch (Exception e)
        {
            Log.Write("windows hello failed: " + e.Message);
            return false;
        }
    }
}
