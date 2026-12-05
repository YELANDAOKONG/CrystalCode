using System.Collections.Immutable;

namespace CrystalCode.Storage.Files;

internal sealed record RemoteFileReference(
    long ContentBytes,
    ImmutableArray<byte> Handle,
    Guid EntryToken,
    DateTimeOffset RecordedUtc,
    DateTimeOffset? RemoteExpiresUtc,
    DateTimeOffset ReuseUntilUtc)
{
    public override string ToString() => nameof(RemoteFileReference);
}
