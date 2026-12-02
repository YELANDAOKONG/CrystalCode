using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>A tool name a child session was allowed to call.</summary>
public sealed class ChildToolEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public string ChildId { get; set; } = string.Empty;

    public int Position { get; set; }

    public string Name { get; set; } = string.Empty;
}
