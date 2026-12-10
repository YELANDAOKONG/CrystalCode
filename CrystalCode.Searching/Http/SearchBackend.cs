using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

using CrystalCode.Plugins.Search;
using CrystalCode.Plugins.Search.Interfaces;

namespace CrystalCode.Searching.Http;

/// <summary>Executes a single provider request with the credential supplied by the host.</summary>
internal abstract class SearchBackend(SearchHttp http) : IPluginSearchBackend
{
    public abstract string Name { get; }
    public abstract string Title { get; }
    public abstract string KeyVariable { get; }
    public virtual bool RequiresKey => true;

    protected abstract string DefaultEndpoint { get; }
    protected abstract string EndpointVariable { get; }
    protected virtual string Accept => "application/json";

    public async Task<string> SearchAsync(
        PluginSearchRequest request,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (RequiresKey && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new PluginSearchException(
                $"An API key is required for {Title} search. Set {KeyVariable} or add the key to web-credentials.json.");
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

    protected abstract JsonObject BuildBody(PluginSearchRequest request);

    protected abstract string ReadResponse(string body);

    protected virtual void ApplyCredential(HttpRequestMessage message, string apiKey) =>
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
}
