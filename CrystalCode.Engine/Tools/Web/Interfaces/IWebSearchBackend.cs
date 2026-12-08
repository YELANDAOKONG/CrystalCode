namespace CrystalCode.Engine.Tools.Web.Interfaces;

/// <summary>
/// One web search service. The engine knows a backend only by this contract:
/// a name, whether it needs a key, and a search call. Endpoints, request
/// bodies, and response formats belong to the implementation.
/// </summary>
public interface IWebSearchBackend
{
    /// <summary>Gets the stable lower-case name an operator selects, such as in <c>/web provider</c>.</summary>
    string Name { get; }

    /// <summary>Gets the name shown to the operator.</summary>
    string Title { get; }

    /// <summary>Gets whether a call without a key always fails.</summary>
    bool RequiresKey { get; }

    /// <summary>Gets the process environment variable that supplies the key, if the backend has one.</summary>
    string? KeyVariable { get; }

    /// <summary>
    /// Runs one search and returns model-ready text. Throws
    /// <see cref="WebToolException"/> with a message that carries no secret.
    /// </summary>
    Task<string> SearchAsync(WebSearchQuery query, string? apiKey, CancellationToken cancellationToken);
}
