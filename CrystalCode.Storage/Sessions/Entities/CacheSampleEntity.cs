using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>Cache usage of one request, dated when the request started.</summary>
public sealed class CacheSampleEntity : ISequenceRow
{
    public string SessionId { get; set; } = string.Empty;

    public int Position { get; set; }

    public long Hash { get; set; }

    public DateTimeOffset StartedUtc { get; set; }

    public long? InputTokens { get; set; }

    public long? ReadTokens { get; set; }

    public long? WriteTokens { get; set; }

    public long? UncachedInputTokens { get; set; }

    public string? Scope { get; set; }

    public string? Provider { get; set; }

    public string? Model { get; set; }

    public List<CacheSampleWriteEntity> Writes { get; set; } = [];
}
