using System.Net;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Reads the title and the picture of the page behind a link that was copied on this PC (PROTOCOL.md §14.4, §15.3). Each is one request without
/// cookies, credentials or a referrer, which runs no scripts and loads nothing else.</summary>
/// <param name="languages">The user's languages, for pages that come in several.</param>
internal sealed class LinkPreviewReader(HttpMessageHandler handler, Func<string> languages)
{
    const int MaxRedirects = 5;
    const int MaxPicture = 5 * 1_048_576;
    /// <summary>How much of a page is looked at first. Most say everything within that.</summary>
    const int FirstPiece = 32_768;
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);

    /// <summary>When the network fails there is one more try for the page after this time.</summary>
    public TimeSpan TryAgain { get; init; } = TimeSpan.FromSeconds(60);

    readonly HttpClient _http = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Every redirect is looked at before it is followed.</summary>
    public static HttpMessageHandler NewHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = Limit,
    };

    /// <summary>The title, empty when it has none, and the address of the picture. Null: the page cannot be read.</summary>
    /// <param name="address">From <see cref="LinkTitles.AddressToRead"/>.</param>
    /// <param name="wanted">Asked before the second try.</param>
    public async Task<(string Title, string? Picture)?> ReadPageAsync(string address, Func<bool> wanted)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await InTimeAsync(time => PageAsync(address, time)); }
            catch (Exception e)
            {
                Log.Write("page of a link: " + Reason(e));
                if (attempt > 0 || e is not (HttpRequestException or OperationCanceledException or IOException)) return null;
            }
            await Task.Delay(TryAgain);
            if (!wanted()) return null;
        }
    }

    /// <summary>The picture as it is on the web, empty when there is none of a kind and size that is taken. Null: the network failed.</summary>
    /// <param name="address">From <see cref="LinkTitles.ReadPage"/>.</param>
    public async Task<byte[]?> ReadPictureAsync(string address)
    {
        try { return await InTimeAsync(time => PictureAsync(address, time)); }
        catch (Exception e)
        {
            Log.Write("picture of a link: " + Reason(e));
            return null;
        }
    }

    /// <summary>Looking through a large page takes a moment, which the UI thread does not have.</summary>
    static async Task<T> InTimeAsync<T>(Func<CancellationToken, Task<T>> request)
    {
        using var time = new CancellationTokenSource(Limit);
        return await Task.Run(() => request(time.Token));
    }

    /// <summary>The message of the exception has the server of the link in it, which has no place in a log.</summary>
    static string Reason(Exception e) => (e as HttpRequestException)?.HttpRequestError.ToString() ?? e.GetType().Name;

    async Task<(string Title, string? Picture)?> PageAsync(string address, CancellationToken time)
    {
        using var answer = await AskAsync(address, LinkTitles.IsReadable, ["text/html", "application/xhtml+xml"], "text/html", languages(), time);
        if (answer is null) return null;
        var (type, page) = (answer.Content.Headers.ContentType!.ToString(), answer.RequestMessage!.RequestUri!.AbsoluteUri);
        using var stream = await answer.Content.ReadAsStreamAsync(time);
        var body = new byte[LinkTitles.MaxBody];
        for (int length = 0, end = FirstPiece; ; end *= 2)
        {
            length += await stream.ReadAtLeastAsync(body.AsMemory(length, end - length), end - length, throwOnEndOfStream: false, time);
            if (LinkTitles.ReadPage(body.AsSpan(0, length), type, page, more: length == end && end < body.Length) is { } read) return read;
        }
    }

    async Task<byte[]> PictureAsync(string address, CancellationToken time)
    {
        string[] types = ["image/jpeg", "image/png", "image/webp", "image/gif"];
        using var answer = await AskAsync(address, to => LinkTitles.PictureAddress(to, to) is not null, types, string.Join(',', types), null, time);
        if (answer is null || answer.Content.Headers.ContentLength > MaxPicture) return [];
        using var stream = await answer.Content.ReadAsStreamAsync(time);
        var data = new byte[MaxPicture + 1];
        var length = await stream.ReadAtLeastAsync(data, data.Length, throwOnEndOfStream: false, time);
        return length <= MaxPicture ? data[..length] : [];
    }

    /// <summary>The answer to a GET after at most five redirects. Null: it is of no use.</summary>
    /// <param name="allowed">Whether this address may be asked, also when a page redirects there.</param>
    async Task<HttpResponseMessage?> AskAsync(string address, Func<string, bool> allowed, string[] types, string accept, string? language, CancellationToken time)
    {
        for (var redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            // What is requested is what .NET reads in the address, so that is checked as well.
            if (!allowed(address) || !Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
                uri is not { Scheme: "https", IsDefaultPort: true, UserInfo: "" }) return null;
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("Accept", accept);
            if (language is not null) request.Headers.TryAddWithoutValidation("Accept-Language", language);
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (compatible; Nearclip; +https://ivlis-studio.github.io/nearclip/)");
            var answer = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time);
            if (answer.StatusCode == HttpStatusCode.OK && types.Contains(answer.Content.Headers.ContentType?.MediaType?.ToLowerInvariant())) return answer;
            using (answer)
            {
                if (answer.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                    HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect) || answer.Headers.Location is not { } location) return null;
                address = new Uri(uri, location).AbsoluteUri;
            }
        }
        return null;
    }
}
