namespace CrystalCode.Searching.Interfaces;

/// <summary>A web search service that executes a single request.</summary>
public interface IWebSearchBackend
{
    /// <summary>Gets the stable lower-case name an operator selects.</summary>
    string Name { get; }

    /// <summary>Gets the name shown to the operator.</summary>
    string Title { get; }

    /// <summary>Gets whether a call without an API key always fails.</summary>
    bool RequiresKey { get; }

    /// <summary>Gets the environment variable that supplies the key, if available.</summary>
    string? KeyVariable { get; }

    /// <summary>
    /// Returns model-ready text, or an empty string when there are no results.
    /// Throws <see cref="SearchException"/> for a reportable failure.
    /// </summary>
    Task<string> SearchAsync(SearchRequest request, string? apiKey, CancellationToken cancellationToken);
}
