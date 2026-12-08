namespace CrystalCode.Engine.Events;

/// <summary>
/// The web tool choices that wait for the next turn. <see cref="Provider"/> is
/// null while the first registered backend is still the one in use.
/// </summary>
public sealed record PendingWebTools(
    bool Enabled,
    string? Provider,
    bool Fallback,
    IReadOnlyList<string> FallbackOrder)
{
    public bool Equals(PendingWebTools? other) =>
        other is not null
        && Enabled == other.Enabled
        && Provider == other.Provider
        && Fallback == other.Fallback
        && FallbackOrder.SequenceEqual(other.FallbackOrder);

    public override int GetHashCode() =>
        HashCode.Combine(Enabled, Provider, Fallback, string.Join(',', FallbackOrder));
}
