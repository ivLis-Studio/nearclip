using Nearclip.App.Platform;

namespace Nearclip.App.Model;

/// <summary>"Nearby over Bluetooth" (PROTOCOL.md §16.10, DESIGN.md §11.12). Nothing of it exists until the user turns it on.</summary>
internal sealed partial class AppModel
{
    BluetoothRadio? _bluetooth;

    /// <summary>What keeps it from working.</summary>
    public BluetoothProblem? NearbyProblem { get; private set; }

    public void SetNearby(bool on)
    {
        Settings.Nearby = on;
        RunNearby();
        SaveSettings();
    }

    void RunNearby()
    {
        if (Settings.Nearby) _bluetooth ??= new BluetoothRadio(_node, problem => _ui.TryEnqueue(() =>
        {
            NearbyProblem = problem;
            Raise(ModelChange.Network);
        }));
        _bluetooth?.Set(Settings.Nearby);
    }

    /// <summary>The PC woke up.</summary>
    public void RestartNearby() => _bluetooth?.StartAgain();

    /// <summary>Nearclip quits.</summary>
    public void EndNearby() => _bluetooth?.Dispose();
}
