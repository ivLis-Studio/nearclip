using System.Net;

namespace Nearclip.Core;

/// <summary>Asks for the newest version and gets its files (PROTOCOL.md §17.2), without a word about this PC or its user. Every address is looked at before it is asked, also the one that an
/// answer leads on to: GitHub has its files on another server.</summary>
public sealed class ReleaseServer(Uri feed)
{
    const int MostRedirects = 5;
    /// <summary>More than the answer of GitHub, the list of sums and its signature have.</summary>
    const int MostText = 1 << 20;

    readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>For so long nothing may come.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The newest version. Null: none that is for this processor.</summary>
    public async Task<AppRelease?> NewestAsync(string file, CancellationToken cancel = default) => AppRelease.Read(await ReadAsync(feed, cancel), file, feed);

    /// <summary>A small file.</summary>
    public async Task<byte[]> ReadAsync(Uri address, CancellationToken cancel = default)
    {
        using var text = new MemoryStream();
        await CopyAsync(address, text, MostText, null, cancel);
        return text.ToArray();
    }

    /// <summary>The ZIP of a version.</summary>
    /// <param name="progress">How many bytes there are.</param>
    public async Task DownloadAsync(AppRelease release, string path, IProgress<long> progress, CancellationToken cancel)
    {
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        if (await CopyAsync(release.File, file, release.Size, progress, cancel) < release.Size) throw new IOException("the download broke off");
    }

    /// <returns>How many bytes there were.</returns>
    /// <param name="most">More than that is something else.</param>
    async Task<long> CopyAsync(Uri address, Stream to, long most, IProgress<long>? progress, CancellationToken cancel)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        patience.CancelAfter(Patience);
        using var answer = await AskAsync(address, patience.Token);
        await using var from = await answer.Content.ReadAsStreamAsync(patience.Token);
        var piece = new byte[1 << 16];
        for (long all = 0; ;)
        {
            var length = await from.ReadAsync(piece, patience.Token);
            if (length == 0) return all;
            if ((all += length) > most) throw new InvalidDataException("more than there should be");
            await to.WriteAsync(piece.AsMemory(0, length), cancel);
            progress?.Report(all);
            patience.CancelAfter(Patience);
        }
    }

    async Task<HttpResponseMessage> AskAsync(Uri address, CancellationToken cancel)
    {
        for (var redirects = 0; redirects <= MostRedirects; redirects++)
        {
            if (!AppRelease.IsAllowed(address, feed)) throw new InvalidDataException("an address that is not followed");
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            // GitHub does not answer without one.
            request.Headers.Add("User-Agent", "Nearclip");
            var answer = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            if (answer.StatusCode == HttpStatusCode.OK) return answer;
            using (answer)
                address = (int)answer.StatusCode is 301 or 302 or 303 or 307 or 308 && answer.Headers.Location is { } next ? new Uri(address, next)
                    : throw new HttpRequestException("the answer is " + (int)answer.StatusCode);
        }
        throw new HttpRequestException("one address after the other");
    }
}
