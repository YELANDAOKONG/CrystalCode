namespace CrystalCode.Engine.Tools.Web;

/// <summary>
/// One validated web search call, independent of any search provider.
/// </summary>
/// <param name="Query">The search text.</param>
/// <param name="NumResults">The number of results requested; a provider may return fewer.</param>
/// <param name="Effort">One of <c>auto</c>, <c>fast</c>, or <c>deep</c>; a provider may ignore it.</param>
/// <param name="MaxCharacters">The cap on the returned text, when the model asked for one.</param>
public sealed record WebSearchQuery(
    string Query,
    int NumResults,
    string Effort,
    int? MaxCharacters);
