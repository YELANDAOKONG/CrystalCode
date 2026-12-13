using System.Collections.Immutable;

namespace CrystalCode.Engine.Home;

/// <summary>Session backend selection and source-based defaults for saved-session summaries.</summary>
public sealed record SessionStorageOptions(
    SessionStorageKind Storage = SessionStorageKind.Sqlite,
    bool SearchAllBackends = false)
{
    internal ImmutableDictionary<string, SessionCategory> Categories { get; init; }
        = ImmutableDictionary<string, SessionCategory>.Empty;

    internal SessionCategory? CategoryFor(string? source) =>
        source is not null && Categories.TryGetValue(source, out var category) ? category : null;
}
