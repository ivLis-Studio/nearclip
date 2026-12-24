using System.Net;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Reads the title of the page behind a link that was copied on this PC (PROTOCOL.md §14.4): one request without cookies,
/// credentials or a referrer, which runs no scripts and loads nothing else.</summary>
/// <param name="languages">The user's languages, for pages that come in several.</param>
internal sealed class LinkTitleReader(HttpMessageHandler handler, Func<string> languages)
{
    const int MaxRedirects = 5;
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(8);

    /// <summary>When the network fails there is one more try after this time.</summary>
    public TimeSpan TryAgain { get; init; } = TimeSpan.FromSeconds(60);

    readonly HttpClient _http = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Every redirect is looked at before it is followed.</summary>
    public static HttpMessageHandler NewHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = Limit,
    };

    /// <summary>The title, or empty when the page has none that can be read.</summary>
    /// <param name="address">From <see cref="LinkTitles.AddressToRead"/>.</param>
    /// <param name="wanted">Asked before the second try.</param>
    public async Task<string> ReadAsync(string address, Func<bool> wanted)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var time = new CancellationTokenSource(Limit);
                // Looking through a large page takes a moment, which the UI thread does not have.
                return await Task.Run(() => RequestAsync(address, time.Token));
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
            {
                Log.Write("title of a link: " + Reason(e));
                if (attempt > 0) return "";
            }
            catch (Exception e)
            {
                Log.Write("title of a link: " + Reason(e));
                return "";
            }
            await Task.Delay(TryAgain);
            if (!wanted()) return "";
        }
    }

    /// <summary>The message of the exception has the server of the link in it, which has no place in a log.</summary>
    static string Reason(Exception e) => (e as HttpRequestException)?.HttpRequestError.ToString() ?? e.GetType().Name;

    async Task<string> RequestAsync(string address, CancellationToken time)
    {
        for (var redirects = 0; redirects <= MaxRedirects; redirects++)
        {
            // What is requested is what .NET reads in the address, so that is checked as well.
            if (!LinkTitles.IsReadable(address) || !Uri.TryCreate(address, UriKind.Absolute, out var page) ||
                page is not { Scheme: "https", IsDefaultPort: true, UserInfo: "" }) return "";
            using var request = new HttpRequestMessage(HttpMethod.Get, page);
            request.Headers.TryAddWithoutValidation("Accept", "text/html");
            request.Headers.TryAddWithoutValidation("Accept-Language", languages());
            request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (compatible; Nearclip; +https://ivlis-studio.github.io/nearclip/)");
            using var answer = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time);
            if (answer.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect && answer.Headers.Location is { } location)
            {
                address = new Uri(page, location).AbsoluteUri;
                continue;
            }
            var type = answer.Content.Headers.ContentType;
            if (answer.StatusCode != HttpStatusCode.OK || type?.MediaType?.ToLowerInvariant() is not ("text/html" or "application/xhtml+xml")) return "";
            using var stream = await answer.Content.ReadAsStreamAsync(time);
            var body = new byte[LinkTitles.MaxBody];
            var length = await stream.ReadAtLeastAsync(body, body.Length, throwOnEndOfStream: false, time);
            return LinkTitles.PageTitle(body[..length], type.ToString());
        }
        return "";
    }
}
