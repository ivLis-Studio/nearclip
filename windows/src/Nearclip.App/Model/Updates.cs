using System.Runtime.InteropServices;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

internal enum UpdateStep
{
    /// <summary>Nothing is going on.</summary>
    None,
    Loading,
    Installing,
    /// <summary>It did not work. This version goes on.</summary>
    Failed,
    /// <summary>What was downloaded is not what it should be.</summary>
    Untrusted,
    /// <summary>Nearclip cannot write to the folder it is in.</summary>
    Folder,
    /// <summary>This version has just taken the place of an older one.</summary>
    Done,
}

/// <summary>New versions of the edition from GitHub (DESIGN.md §12.3, PROTOCOL.md §17.2): looks for them, and puts one into the place of this one when the user says so. The edition from the
/// Microsoft Store leaves all of that to the Store. UI thread.</summary>
internal sealed class Updates(AppSettings settings)
{
    /// <summary>The one for this processor.</summary>
    static readonly string ZipName = $"Nearclip-Windows-{(RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64")}.zip";
    static readonly Version Running = AppRelease.ParseVersion(AppHost.AppVersion)!;
    static readonly TimeSpan Hour = TimeSpan.FromHours(1), Day = TimeSpan.FromDays(1);

    readonly ReleaseServer _server = new(Feed());
    readonly UpdateFolder _folder = new(AppContext.BaseDirectory);
    Task _cleaning = Task.CompletedTask;
    Task? _looking;
    CancellationTokenSource? _loading;
    /// <summary>When the last look had an answer, and when it is time for the next one.</summary>
    TimeSpan? _lastLook;
    TimeSpan _nextLook;

    public static bool AreHere => !PackageInfo.IsPackaged;

    public event Action? Changed;
    public UpdateStep Step { get; private set; }
    /// <summary>How much of the download is there, in bytes.</summary>
    public long Received { get; private set; }
    public long Size { get; private set; }
    /// <summary>What the last look found. True: this is the newest version. False: nobody could say. Null: there is a newer one, or it is not over yet.</summary>
    public bool? IsCurrent { get; private set; }

    /// <summary>A version that is newer than this one, if there is one.</summary>
    public Version? New => AreHere && AppRelease.ParseVersion(settings.NewVersion) is { } version && version > Running ? version : null;

    /// <summary>What is new in the version that this is about, and its files for doing it by hand.</summary>
    public Uri Page => AppRelease.Page(Step == UpdateStep.Done ? Running : New ?? Running);

    /// <summary>NEARCLIP_UPDATE_FEED takes the place of GitHub in tests. What comes from there is checked in the same way.</summary>
    static Uri Feed() => Uri.TryCreate(Environment.GetEnvironmentVariable("NEARCLIP_UPDATE_FEED"), UriKind.Absolute, out var feed) && AppRelease.IsAllowed(feed, feed) ? feed : AppRelease.Feed;

    static string Key()
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("NEARCLIP_UPDATE_KEY") is { Length: > 0 } key) return key;
#endif
        return AppRelease.Key;
    }

    // ------------------------------------------------------------------ looking for a new version

    /// <summary>What the last update has left goes, also after a crash. The process that put this version here can still be on its way out.</summary>
    public void Start()
    {
        if (AreHere) _cleaning = Task.Run(async () =>
        {
            for (var tries = 0; tries < 30 && !_folder.Delete(); tries++) await Task.Delay(1000);
        });
    }

    /// <summary>Every minute, for the first time a minute after the start. A PC that wakes up has found its network by then.</summary>
    public void OnMinute()
    {
        if (AreHere && settings.UpdateAuto && Clock.Running >= _nextLook) _ = LookAsync();
    }

    /// <summary>The user is looking at the page about it.</summary>
    public void LookAgain()
    {
        if (AreHere && !(Clock.Running - _lastLook < Hour)) _ = LookAsync();
    }

    /// <summary>Asks now. While somebody else already does, it waits for the same answer.</summary>
    public Task LookAsync() => _looking is { IsCompleted: false } ? _looking : _looking = AskAsync();

    async Task AskAsync()
    {
        (IsCurrent, _nextLook) = (null, Clock.Running + Hour);
        Changed?.Invoke();
        try
        {
            if (await _server.NewestAsync(ZipName) is { } newest)
            {
                Note(newest);
                (_lastLook, _nextLook) = (Clock.Running, Clock.Running + Day);
                IsCurrent = New is null ? true : null;
            }
            // A version whose files are not all there yet, or an answer from somebody else.
            else IsCurrent = false;
        }
        catch (Exception e)
        {
            Log.Write("look for a new version: " + e.Message);
            IsCurrent = false;
        }
        Changed?.Invoke();
    }

    void Note(AppRelease newest)
    {
        var version = newest.Version > Running ? newest.Version.ToString() : "";
        if (version == settings.NewVersion) return;
        settings.NewVersion = version;
        settings.Save();
    }

    // ------------------------------------------------------------------ the update

    /// <summary>The one button. When all goes well this process ends in here.</summary>
    public async Task UpdateAsync()
    {
        if (New is null || Step is UpdateStep.Loading or UpdateStep.Installing) return;
        _loading = new CancellationTokenSource();
        var cancel = _loading.Token;
        (Received, Size) = (0, 0);
        Go(UpdateStep.Loading);
        try
        {
            await _cleaning;
            if (!await Task.Run(_folder.Make))
            {
                Go(UpdateStep.Folder);
                return;
            }
            // There can be an even newer one by now.
            var release = await _server.NewestAsync(ZipName, cancel) ?? throw new InvalidOperationException("there is no version to download");
            Note(release);
            if (New is null)
            {
                // It was withdrawn.
                IsCurrent = true;
                Go(UpdateStep.None);
                return;
            }
            if (!_folder.HasRoomFor(release.Size)) throw new IOException("there is no room for it");
            Size = release.Size;
            Changed?.Invoke();
            var progress = new Progress<long>(received =>
            {
                var isMore = Format.Megabytes(received, Size) != Format.Megabytes(Received, Size);
                Received = received;
                if (isMore) Changed?.Invoke();
            });
            await Task.Run(() => _server.DownloadAsync(release, _folder.Zip, progress, cancel), cancel);
            var (sums, signature) = (await _server.ReadAsync(release.Sums, cancel), await _server.ReadAsync(release.Signature, cancel));
            Go(UpdateStep.Installing);
            await Task.Run(() =>
            {
                _folder.Unpack(release, ZipName, sums, signature, Running, Key());
                UpdateHelper.Start(_folder);
            });
            Log.Write($"update to {release.Version}");
            // The settings of the new version may come to the front.
            Native.AllowSetForegroundWindow(-1);
            AppHost.Current.Quit();
        }
        catch (Exception e)
        {
            Log.Write("update: " + e.Message);
            await Task.Run(_folder.Delete);
            Go(cancel.IsCancellationRequested ? UpdateStep.None : e is InvalidDataException ? UpdateStep.Untrusted : UpdateStep.Failed);
        }
    }

    public void Cancel() => _loading?.Cancel();

    /// <summary>What became of an update, from the process that has made it.</summary>
    public void Finish(bool isDone) => Go(isDone ? UpdateStep.Done : UpdateStep.Failed);

    /// <summary>The user has seen how the last one ended.</summary>
    public void Forget()
    {
        if (Step is not (UpdateStep.Loading or UpdateStep.Installing)) Go(UpdateStep.None);
    }

    void Go(UpdateStep step)
    {
        if (step == Step) return;
        Step = step;
        Changed?.Invoke();
    }
}
