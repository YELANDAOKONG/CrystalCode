using CrystalCode.Storage.Sessions.Entities;

namespace CrystalCode.Storage.Sessions;

/// <summary>The pursued objective and its checker history as they are stored.</summary>
public sealed class StoredPursuit
{
    public required PursuitEntity Header { get; init; }

    public IReadOnlyList<PursueCheckEntity> Checks { get; init; } = [];
}
