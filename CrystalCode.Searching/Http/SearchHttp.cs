using System.Net;
using System.Text;

using CrystalCode.Plugins.Search;

namespace CrystalCode.Searching.Http;

/// <summary>Sends one prepared search request with a deadline and a response size limit.</summary>
internal sealed class SearchHttp(HttpClient client, Func<string, string?> environment)
{
    internal const int MaximumResponseBytes = 512 * 1024;

    private const int TimeoutSeconds = 25;
    private const string UserAgent = "crystal-code-web-tools/1";

    internal static HttpClient SharedClient { get; } = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        AllowAutoRedirect = false
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public Uri ResolveEndpoint(string defaultEndpoint, string endpointVariable)
    {
        var configured = environment(endpointVariable);
        var endpointText = string.IsNullOrWhiteSpace(configured) ? defaultEndpoint : configured.Trim();
        if (!Uri.TryCreate(endpointText, UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            throw new PluginSearchException(
                $"Environment variable {endpointVariable} must be an absolute http or https URL.");
        }

        return endpoint;
    }

    public async Task<string> SendAsync(
        HttpRequestMessage message,
        string title,
        CancellationToken cancellationToken)
    {
        message.Headers.UserAgent.ParseAdd(UserAgent);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
        try
        {
            using var response = await client
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var status = response.StatusCode;
                throw new PluginSearchException(
                    $"{title} search failed with HTTP status {(int)status}.",
                    canFallBack: status == HttpStatusCode.TooManyRequests || status >= HttpStatusCode.InternalServerError);
            }

            var content = response.Content;
            await content.LoadIntoBufferAsync(MaximumResponseBytes, timeout.Token).ConfigureAwait(false);
            var bytes = await content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw new PluginSearchException($"Response too large (exceeds {MaximumResponseBytes} bytes).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PluginSearchException("Network request failed or timed out.", canFallBack: true);
        }
        catch (HttpRequestException)
        {
            throw new PluginSearchException("Network request failed or timed out.", canFallBack: true);
        }
    }
}
