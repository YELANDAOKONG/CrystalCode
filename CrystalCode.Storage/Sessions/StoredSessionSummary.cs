namespace CrystalCode.Storage.Sessions;

/// <summary>The list columns of one saved session.</summary>
public sealed record StoredSessionSummary(
    string Id,
    string? Workspace,
    bool PlanMode,
    DateTimeOffset? CreatedUtc,
    DateTimeOffset? UpdatedUtc,
    int UserTurns,
    string FirstUserText,
    string? Mode,
    string? Topic,
    string? Source,
    string? Category);
