namespace Nearclip.App.Platform;

/// <summary>Battery and battery saver of this PC (GetSystemPowerStatus).</summary>
/// <param name="Level">0–100; null without a battery.</param>
/// <param name="Charging">Plugged in.</param>
internal sealed record PowerState(int? Level, bool Charging, bool BatterySaver)
{
    const byte NoBattery = 128, Unknown = 255;

    public static PowerState Read()
    {
        if (!Native.GetSystemPowerStatus(out var s)) return new(null, false, false);
        var known = s.BatteryFlag != Unknown && (s.BatteryFlag & NoBattery) == 0 && s.BatteryLifePercent <= 100;
        return new(known ? s.BatteryLifePercent : null, s.ACLineStatus == 1, s.SystemStatusFlag == 1);
    }
}
