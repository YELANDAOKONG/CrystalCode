using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>Cache writes of one request, for one lifetime.</summary>
public sealed class CacheSampleWriteEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public int SamplePosition { get; set; }

    public int Position { get; set; }

    public int LifetimeSeconds { get; set; }

    public long Tokens { get; set; }

    public int Reports { get; set; }
}
