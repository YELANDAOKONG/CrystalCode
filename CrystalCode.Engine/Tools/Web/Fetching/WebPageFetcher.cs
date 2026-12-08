using System.Net;
using System.Text;

using CrystalCode.Engine.Tools.Web.Html;

namespace CrystalCode.Engine.Tools.Web.Fetching;

/// <summary>
/// Fetches one page and converts it to the requested representation.
/// </summary>
internal static class WebPageFetcher
{
    // Some sites serve their text only to a browser-like agent, and say so with
    // a Cloudflare challenge. The first request therefore uses a generic
    // product token; a challenged request is retried once with a plain one.
    private const string DefaultUserAgent = "Mozilla/5.0 (compatible; CrystalCode)";
    private const string ChallengeRetryUserAgent = "CrystalCode";
    private const int MaximumRedirects = 5;

    /// <param name="proxy">The proxy the client uses, or null for direct connections. A request it does not bypass is judged without a local name lookup.</param>
    public static Task<string> FetchAsync(
        HttpClient http,
        FetchRequest request,
        IWebProxy? proxy,
        CancellationToken cancellationToken) =>
        FetchAsync(
            http,
            request,
            (url, token) => WebAddressPolicy.IsPublicHostAsync(
                url.Host,
                viaProxy: proxy is not null && !proxy.IsBypassed(url),
                token),
            cancellationToken);

    /// <summary>The same fetch with the destination check supplied, so a test needs no network.</summary>
    internal static async Task<string> FetchAsync(
        HttpClient http,
        FetchRequest request,
        Func<Uri, CancellationToken, Task<bool>> isPublic,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(isPublic);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(request.TimeoutSeconds));
        try
        {
            using var response = await SendAsync(http, request, isPublic, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new WebToolException($"Page fetch failed with HTTP status {(int)response.StatusCode}.");
            }

            var mime = response.Content.Headers.ContentType?.MediaType?.Trim().ToLowerInvariant() ?? string.Empty;
            EnsureSupportedContentType(mime);
            var body = WebCharset.Decode(
                await WebResponse
                    .ReadBytesAsync(response, WebLimits.MaximumFetchResponseBytes, timeout.Token)
                    .ConfigureAwait(false),
                response.Content.Headers.ContentType?.CharSet);
            return WebText.Truncate(Convert(body, request.Format, mime), request.MaxCharacters);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new WebToolException("Network request failed or timed out.");
        }
        catch (HttpRequestException exception) when (exception.InnerException is WebAddressRefusedException)
        {
            throw new WebToolException(WebAddressPolicy.RefusalText);
        }
        catch (HttpRequestException)
        {
            throw new WebToolException("Network request failed or timed out.");
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient http,
        FetchRequest request,
        Func<Uri, CancellationToken, Task<bool>> isPublic,
        CancellationToken cancellationToken)
    {
        var response = await SendFollowingAsync(http, request, DefaultUserAgent, isPublic, cancellationToken).ConfigureAwait(false);
        if (!IsCloudflareChallenge(response))
        {
            return response;
        }

        response.Dispose();
        return await SendFollowingAsync(http, request, ChallengeRetryUserAgent, isPublic, cancellationToken).ConfigureAwait(false);
    }

    // The client does not follow redirects, so every hop is checked here
    // before it is requested: a public page cannot send the fetch to a
    // loopback, private, or metadata address.
    private static async Task<HttpResponseMessage> SendFollowingAsync(
        HttpClient http,
        FetchRequest request,
        string userAgent,
        Func<Uri, CancellationToken, Task<bool>> isPublic,
        CancellationToken cancellationToken)
    {
        var url = request.Url;
        for (var hop = 0; ; hop++)
        {
            if (!await isPublic(url, cancellationToken).ConfigureAwait(false))
            {
                throw new WebToolException(WebAddressPolicy.RefusalText);
            }

            var response = await http
                .SendAsync(CreateRequest(url, request.Format, userAgent), HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode) || response.Headers.Location is not { } location)
            {
                return response;
            }

            response.Dispose();
            if (hop >= MaximumRedirects)
            {
                throw new WebToolException($"The page redirected more than {MaximumRedirects} times.");
            }

            var next = location.IsAbsoluteUri ? location : new Uri(url, location);
            if (next.Scheme != Uri.UriSchemeHttp && next.Scheme != Uri.UriSchemeHttps)
            {
                throw new WebToolException("The page redirected to an address that is not http or https.");
            }

            if (!string.IsNullOrEmpty(next.UserInfo))
            {
                throw new WebToolException("The page redirected to a URL that carries credentials.");
            }

            url = next;
        }
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static HttpRequestMessage CreateRequest(Uri url, PageFormat format, string userAgent)
    {
        var message = new HttpRequestMessage(HttpMethod.Get, url);
        message.Headers.UserAgent.ParseAdd(userAgent);
        message.Headers.Accept.ParseAdd(AcceptFor(format));
        message.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        return message;
    }

    private static bool IsCloudflareChallenge(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.Forbidden
        && response.Headers.TryGetValues("cf-mitigated", out var values)
        && values.Any(value => string.Equals(value, "challenge", StringComparison.OrdinalIgnoreCase));

    private static string AcceptFor(PageFormat format) => format switch
    {
        PageFormat.Markdown => "text/markdown;q=1.0, text/plain;q=0.8, text/html;q=0.7, */*;q=0.1",
        PageFormat.Text => "text/plain;q=1.0, text/markdown;q=0.9, text/html;q=0.8, */*;q=0.1",
        PageFormat.Html => "text/html;q=1.0, application/xhtml+xml;q=0.9, text/plain;q=0.8, */*;q=0.1",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static void EnsureSupportedContentType(string mime)
    {
        if (mime.StartsWith("image/", StringComparison.Ordinal) && mime != "image/svg+xml")
        {
            throw new WebToolException($"Unsupported fetched image content type: {mime}.");
        }

        if (mime.Length > 0 && !IsTextual(mime))
        {
            throw new WebToolException($"Unsupported fetched file content type: {mime}.");
        }
    }

    private static bool IsTextual(string mime) =>
        mime.StartsWith("text/", StringComparison.Ordinal)
        || mime is "application/json" or "application/xml" or "application/javascript" or "application/x-javascript"
        || mime.EndsWith("+json", StringComparison.Ordinal)
        || mime.EndsWith("+xml", StringComparison.Ordinal);

    private static string Convert(string body, PageFormat format, string mime)
    {
        if (format == PageFormat.Html || !mime.Contains("html", StringComparison.Ordinal))
        {
            return body;
        }

        return format == PageFormat.Text
            ? HtmlTextExtractor.ExtractText(body)
            : HtmlMarkdownConverter.Convert(body);
    }
}
