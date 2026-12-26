using System.Text.Json;
using System.Text.Json.Serialization;
using Nearclip.App.Platform;

namespace Nearclip.App.Model;

/// <summary>Where a card stands: how far from the nearest corner of the screen, so that it fits any screen.</summary>
internal sealed record CardPlace(bool Left, bool Top, double X, double Y);

/// <summary>Where a window stands in pixels, and its size for a display with 100 % scaling. IsLarge: it fills the screen, and has these when it does not.</summary>
internal sealed record WindowPlace(int X, int Y, double Width, double Height, bool IsLarge);

/// <summary>The shortcut of a pinned item (DESIGN.md §9.2).</summary>
/// <param name="MissingSince">When the item disappeared, in Unix milliseconds; 0: it is there.</param>
internal sealed record ItemShortcut(HotKey Keys, long MissingSince = 0);

/// <summary>User preferences (DESIGN.md §4.6), persisted as JSON in %LOCALAPPDATA%\Nearclip\settings.json.</summary>
internal sealed class AppSettings
{
    public bool Paused { get; set; }
    /// <summary>When a timed pause ends, in Unix milliseconds; 0: when the user resumes (DESIGN.md §8.4).</summary>
    public long PausedUntil { get; set; }
    public bool AutoApply { get; set; } = true;
    public bool SyncImages { get; set; } = true;
    public bool ShowToasts { get; set; } = true;
    /// <summary>What is chosen in the history is pasted right away, and not only copied (DESIGN.md §10.5).</summary>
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
    /// <summary>Devices without a shared network find each other over Bluetooth (DESIGN.md §11.12).</summary>
    public bool Nearby { get; set; }
    /// <summary>Card numbers, keys and tokens copied here are marked sensitive (DESIGN.md §7.3, PROTOCOL.md §12.6).</summary>
    public bool DetectSensitive { get; set; } = true;
    /// <summary>Ask for Windows Hello before showing history (DESIGN.md §7.3).</summary>
    public bool AppLock { get; set; }
    /// <summary>Minutes the history may stay closed before it locks again; 0 locks at once.</summary>
    public int LockAfterMinutes { get; set; } = 5;
    /// <summary>Files copied in File Explorer go to the other computers (PROTOCOL.md §12.7).</summary>
    public bool SendCopiedFiles { get; set; } = true;
    /// <summary>Batches copied on another computer are taken without asking, up to <see cref="ReceiveWifi"/>.</summary>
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
    /// <summary>Days to keep text with links, and images (DESIGN.md §9.10); 0: forever. Null: what <see cref="RetentionDays"/> says,
    /// which was for both before 1.7.</summary>
    public int? RetentionText { get; set; }
    public int? RetentionImages { get; set; }
    /// <summary>Sensitive text leaves the clipboard of this PC after three minutes (PROTOCOL.md §14.8).</summary>
    public bool ClearSensitive { get; set; } = true;
    /// <summary>Copies carry the name of the app they were made in (DESIGN.md §9.6).</summary>
    public bool SourceApps { get; set; } = true;
    /// <summary>The page behind a link that is copied here is opened once for its title and picture (PROTOCOL.md §15.3).</summary>
    public bool LinkTitles { get; set; }
    /// <summary>Folders of pinned items that are closed in the history of this PC (DESIGN.md §9.5).</summary>
    public List<string> ClosedFolders { get; set; } = [];
    /// <summary>The history does not offer to get the earlier one any more (DESIGN.md §11.3).</summary>
    public bool HistoryOfferClosed { get; set; }
    /// <summary>How the history opens (DESIGN.md §10.4): popup | bar, which is the row of cards along the bottom of the screen.</summary>
    public string Look { get; set; } = "popup";
    /// <summary>The height of that row, for text of the usual size.</summary>
    public double BarHeight { get; set; } = 344;
    /// <summary>Its cards have one line each.</summary>
    public bool SmallCards { get; set; }
    /// <summary>Opens and ends a list for pasting in order (DESIGN.md §9.1). Without a key there is no shortcut.</summary>
    public HotKey QueueHotKey { get; set; } = new(Native.MOD_WIN | Native.MOD_ALT, 0x43); // C
    /// <summary>Where the user moved the card for pasting in order.</summary>
    public CardPlace? QueuePlace { get; set; }
    /// <summary>Shortcuts of pinned items on this PC, by the id of the clip (DESIGN.md §9.2).</summary>
    public Dictionary<string, ItemShortcut> ItemShortcuts { get; set; } = [];
    /// <summary>Where received files go (DESIGN.md §9.13). "": they stay in Nearclip.</summary>
    public string FilesFolder { get; set; } = "";
    /// <summary>The largest file in bytes that is taken without asking (DESIGN.md §9.14). 0: always ask, null: any size.</summary>
    public long? ReceiveWifi { get; set; } = 30_000_000;
    /// <summary>The same on a metered connection. 0: wait for Wi-Fi, null: no difference.</summary>
    public long? ReceiveMetered { get; set; } = 10_000_000;
    /// <summary>Where the settings were the last time (DESIGN.md §12.2).</summary>
    public WindowPlace? SettingsPlace { get; set; }
    /// <summary>Looks for a new version once a day (DESIGN.md §12.3).</summary>
    public bool UpdateAuto { get; set; } = true;
    /// <summary>The newest version that was found, so that it shows right after a start. "": there was none.</summary>
    public string NewVersion { get; set; } = "";

    [JsonIgnore] public string? FilePath { get; private set; }

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static AppSettings Load(string path)
    {
        var s = Read(path) is { } text ? Parse(text) : new();
        s.FilePath = path;
        return s;
    }

    /// <summary>The file, or null when there is none yet. A virus scanner or a backup program can have it open for a moment. When that lasts,
    /// Nearclip rather does not start: with the settings of a new user it would delete everything that is older than 30 days.</summary>
    static string? Read(string path)
    {
        for (var tries = 0; ; tries++)
        {
            try { return File.ReadAllText(path); }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (tries == 20)
                {
                    Log.Write("settings cannot be read: " + e.Message);
                    throw;
                }
                Thread.Sleep(50);
            }
        }
    }

    /// <summary>A value that cannot be read, from a later version perhaps, costs only itself, and not the time to keep the history or App lock.</summary>
    static AppSettings Parse(string text)
    {
        try { return JsonSerializer.Deserialize<AppSettings>(text, Options) ?? new(); }
        catch (JsonException) { }
        var readable = new List<string>();
        try
        {
            using var file = JsonDocument.Parse(text);
            if (file.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var value in file.RootElement.EnumerateObject())
                    try
                    {
                        JsonSerializer.Deserialize<AppSettings>($"{{{value}}}", Options);
                        readable.Add(value.ToString());
                    }
                    catch (JsonException) { }
        }
        catch (JsonException) { } // it is not JSON at all
        return JsonSerializer.Deserialize<AppSettings>($"{{{string.Join(',', readable)}}}", Options)!;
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
