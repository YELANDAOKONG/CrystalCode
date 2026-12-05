using CrystalCode.Storage.Files;

namespace CrystalCode.Engine.Files;

/// <summary>The reference for the current request and, when cached, the exact entry it came from.</summary>
internal sealed record PreparedFileReference<T>(
    T Reference,
    RemoteFileKey? CacheKey = null,
    Guid? EntryToken = null,
    bool IsRemote = false) where T : class
{
    public override string ToString() => nameof(PreparedFileReference<>);
}
