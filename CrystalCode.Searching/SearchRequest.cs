namespace CrystalCode.Searching;

/// <summary>
/// One web search call addressed to a single backend.
/// </summary>
internal sealed record SearchRequest(
    string Query,
    SearchProvider Provider,
    int NumResults,
    string Effort,
    int? MaxCharacters);
