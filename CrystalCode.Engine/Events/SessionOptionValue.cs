namespace CrystalCode.Engine.Events;

/// <summary>
/// One value of a <see cref="SessionOption"/>. <see cref="Command"/> is
/// the optional slash spelling for clients that display or accept text commands.
/// <see cref="Group"/> is an optional grouping label, such as a provider.
/// </summary>
public sealed record SessionOptionValue(
    string Value,
    string Name,
    string Command,
    string? Description = null,
    string? Group = null)
{
    /// <summary>False for display-only values such as an unavailable saved model.</summary>
    public bool IsSelectable { get; internal init; } = true;
}
