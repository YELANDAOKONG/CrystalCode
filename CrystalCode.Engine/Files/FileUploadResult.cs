using System.Collections.Immutable;

namespace CrystalCode.Engine.Files;

/// <summary>A ready reference and optional safe data for reconstructing it in a future request.</summary>
public sealed record FileUploadResult<T>(
    T Reference,
    ImmutableArray<byte> CacheHandle = default,
    DateTimeOffset? ReuseUntilUtc = null,
    DateTimeOffset? RemoteExpiresUtc = null) where T : class
{
    /// <summary>Relinquish request cleanup only after the cache commits the reference.</summary>
    public Action? OnPublished { get; init; }

    public override string ToString() => nameof(FileUploadResult<>);
}
