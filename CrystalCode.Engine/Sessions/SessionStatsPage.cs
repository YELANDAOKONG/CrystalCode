namespace CrystalCode.Engine.Sessions;

/// <summary>Totals for the selected scope and window, plus one page of matching UTC activity groups.</summary>
public sealed record SessionStatsPage(
    string Scope, SessionStatsReport Report, IReadOnlyList<ActivitySummary> Activities,
    int Offset, int Limit, int Total);
