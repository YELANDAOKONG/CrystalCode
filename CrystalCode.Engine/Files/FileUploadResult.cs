using System.Collections.Immutable;

namespace CrystalCode.Engine.Files;

/// <summary>A ready reference and optional safe data for reconstructing it in a future request.</summary>
internal sealed record FileUploadResult<T>(
    T Reference,
    ImmutableArray<byte> CacheHandle = default,
    DateTimeOffset? ReuseUntilUtc = null,
    DateTimeOffset? RemoteExpiresUtc = null) where T : class
{
    public override string ToString() => nameof(FileUploadResult<>);
}
