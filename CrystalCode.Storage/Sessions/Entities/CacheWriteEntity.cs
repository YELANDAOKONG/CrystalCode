using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>Cache writes in the session totals, for one lifetime.</summary>
public sealed class CacheWriteEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public int Position { get; set; }

    public int LifetimeSeconds { get; set; }

    public long Tokens { get; set; }

    public int Reports { get; set; }
}
