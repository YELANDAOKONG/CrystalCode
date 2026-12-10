using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

using CrystalCode.Searching;
using CrystalCode.Searching.Interfaces;

namespace CrystalCode.Searching.Providers.Http;

/// <summary>Executes a single provider request with the credential supplied by the host.</summary>
internal abstract class SearchBackend(SearchHttp http) : IWebSearchBackend
{
    public abstract string Name { get; }
    public abstract string Title { get; }
    public abstract string KeyVariable { get; }
    public virtual bool RequiresKey => true;

    protected abstract string DefaultEndpoint { get; }
    protected abstract string EndpointVariable { get; }
    protected virtual string Accept => "application/json";

    public async Task<string> SearchAsync(
        SearchRequest request,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (RequiresKey && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new SearchException($"An API key is required for {Title} search.");
        }

        var endpoint = http.ResolveEndpoint(DefaultEndpoint, EndpointVariable);
        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(BuildBody(request).ToJsonString(), Encoding.UTF8, "application/json")
        };
        message.Headers.Accept.ParseAdd(Accept);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            ApplyCredential(message, apiKey.Trim());
        }

        var body = await http.SendAsync(message, Title, cancellationToken).ConfigureAwait(false);
        return ReadResponse(body);
    }

    protected abstract JsonObject BuildBody(SearchRequest request);

    protected abstract string ReadResponse(string body);

    protected virtual void ApplyCredential(HttpRequestMessage message, string apiKey) =>
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
}
