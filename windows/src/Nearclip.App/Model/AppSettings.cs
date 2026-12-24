using System.Text.Json;
using System.Text.Json.Serialization;
using Nearclip.App.Platform;

namespace Nearclip.App.Model;

/// <summary>User preferences (DESIGN.md §4.6), persisted as JSON in %LOCALAPPDATA%\Nearclip\settings.json.</summary>
internal sealed class AppSettings
{
    public bool Paused { get; set; }
    /// <summary>When a timed pause ends, in Unix milliseconds; 0: when the user resumes (DESIGN.md §8.4).</summary>
    public long PausedUntil { get; set; }
    public bool AutoApply { get; set; } = true;
    public bool SyncImages { get; set; } = true;
    public bool ShowToasts { get; set; } = true;
    public bool PasteAfterChoosing { get; set; }
    public int RetentionDays { get; set; } = 30;
    public bool OnboardingDone { get; set; }
    public bool LoginItemInitialized { get; set; }
    public uint HotKeyModifiers { get; set; } = Native.MOD_WIN | Native.MOD_ALT;
    public uint HotKeyKey { get; set; } = 0x56; // V
    public List<string> IgnoredApps { get; set; } = ["1Password.exe", "Bitwarden.exe", "KeePassXC.exe", "KeePass.exe"];
    /// <summary>system | light | dark</summary>
    public string Theme { get; set; } = "system";
    /// <summary>"" (Windows setting) | en-US | ko-KR | ja-JP | zh-Hans | zh-Hant | es-ES | de-DE</summary>
    public string Language { get; set; } = "";
    /// <summary>Remote connection through the embedded Tailscale node (DESIGN.md §4.7).</summary>
    public bool RemoteEnabled { get; set; }
    /// <summary>Card numbers, keys and tokens copied here are marked sensitive (DESIGN.md §7.3, PROTOCOL.md §12.6).</summary>
    public bool DetectSensitive { get; set; } = true;
    /// <summary>Ask for Windows Hello before showing history (DESIGN.md §7.3).</summary>
    public bool AppLock { get; set; }
    /// <summary>Minutes the history may stay closed before it locks again; 0 locks at once.</summary>
    public int LockAfterMinutes { get; set; } = 5;
    /// <summary>Files copied in File Explorer go to the other computers (PROTOCOL.md §12.7).</summary>
    public bool SendCopiedFiles { get; set; } = true;
    /// <summary>Batches copied on another computer up to 30 MB are taken without asking.</summary>
    public bool ReceiveCopiedFiles { get; set; } = true;
    /// <summary>Links other devices send with "Open on…" open here (PROTOCOL.md §13.2).</summary>
    public bool OpenLinks { get; set; } = true;
    /// <summary>Photos copied here go without the place they were taken (PROTOCOL.md §13.5).</summary>
    public bool RemovePhotoLocation { get; set; } = true;
    /// <summary>Links copied here go without tracking parameters (PROTOCOL.md §13.7).</summary>
    public bool CleanLinks { get; set; }
    /// <summary>History search finds the text in images (PROTOCOL.md §13.4).</summary>
    public bool SearchImages { get; set; } = true;
    /// <summary>Nearclip's windows stay out of screen sharing and recordings (DESIGN.md §8.8).</summary>
    public bool HideInCapture { get; set; }

    [JsonIgnore] public string? FilePath { get; private set; }

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static AppSettings Load(string path)
    {
        AppSettings s;
        try { s = File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new() : new(); }
        catch (Exception) { s = new(); }
        s.FilePath = path;
        return s;
    }

    public void Save()
    {
        if (FilePath is null) return;
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e) { Log.Write("settings save failed: " + e.Message); }
    }
}
