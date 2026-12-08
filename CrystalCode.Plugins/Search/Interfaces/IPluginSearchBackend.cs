namespace CrystalCode.Plugins.Search.Interfaces;

/// <summary>
/// A web search provider. <c>/web provider</c> selects it by <see cref="Name"/>
/// and the <c>web_search</c> tool calls it. The plugin runs in the host
/// process, so it receives the search text and the API key; it must keep both
/// out of exception messages, which the model can see.
/// </summary>
public interface IPluginSearchBackend
{
    /// <summary>
    /// Gets the name an operator selects: lower-case letters, digits, hyphens,
    /// or underscores. A built-in provider with the same name wins.
    /// </summary>
    string Name { get; }

    /// <summary>Gets the name shown to the operator.</summary>
    string Title { get; }

    /// <summary>Gets whether a search without an API key always fails.</summary>
    bool RequiresKey { get; }

    /// <summary>
    /// Gets the environment variable that supplies the key, or null. The host
    /// also reads a key saved under <see cref="Name"/> in
    /// <c>web-credentials.json</c>.
    /// </summary>
    string? KeyVariable { get; }

    /// <summary>
    /// Runs one search and returns model-ready text. Throw
    /// <see cref="PluginSearchException"/> when it fails.
    /// </summary>
    /// <param name="request">The validated search call.</param>
    /// <param name="apiKey">The key, or null when none is configured.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    Task<string> SearchAsync(PluginSearchRequest request, string? apiKey, CancellationToken cancellationToken);
}
