using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>A built-in tool disabled for this session in one mode.</summary>
public sealed class DisabledToolEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    /// <summary><c>plan</c> or <c>work</c>.</summary>
    public string Scope { get; set; } = string.Empty;

    public int Position { get; set; }

    public string Name { get; set; } = string.Empty;
}
