using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>One directory access rule saved with the session.</summary>
public sealed class AccessRuleEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public int Position { get; set; }

    public string Path { get; set; } = string.Empty;

    public string Mode { get; set; } = string.Empty;

    public string? SourcePath { get; set; }
}
