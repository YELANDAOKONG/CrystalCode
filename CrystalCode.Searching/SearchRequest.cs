namespace CrystalCode.Searching;

/// <summary>One validated web search request.</summary>
/// <param name="Query">The search text.</param>
/// <param name="NumResults">The requested result count. A provider may return fewer.</param>
/// <param name="Effort">One of <c>auto</c>, <c>fast</c>, or <c>deep</c>. A provider may ignore it.</param>
/// <param name="MaxCharacters">The caller's character budget, when specified. The caller enforces it.</param>
public sealed record SearchRequest(string Query, int NumResults, string Effort, int? MaxCharacters);
