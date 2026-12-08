using CrystalCode.Engine.Tools.Web;
using CrystalCode.Engine.Tools.Web.Interfaces;

namespace CrystalCode.Searching;

/// <summary>
/// Adapts one <see cref="SearchProvider"/> to the engine's search backend contract.
/// </summary>
internal sealed class WebSearchBackend : IWebSearchBackend
{
    private readonly SearchProviderDefinition _definition;
    private readonly HttpClient _http;
    private readonly Func<string, string?> _environment;

    public WebSearchBackend(
        SearchProviderDefinition definition,
        HttpClient http,
        Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(environment);
        _definition = definition;
        _http = http;
        _environment = environment;
    }

    public string Name => _definition.Name;

    public string Title => _definition.Title;

    public bool RequiresKey => _definition.RequiresKey;

    public string? KeyVariable => _definition.KeyVariable;

    public Task<string> SearchAsync(
        WebSearchQuery query,
        string? apiKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var settings = SearchSettings.Resolve(_definition.Provider, apiKey, _environment);
        var request = new SearchRequest(
            query.Query,
            _definition.Provider,
            query.NumResults,
            query.Effort,
            query.MaxCharacters);
        return WebSearchClient.SearchAsync(_http, settings, request, cancellationToken);
    }
}
