using System.Collections.Immutable;

using CrystalCode.Engine.Files.Interfaces;

namespace CrystalCode.Engine.Files;

/// <summary>Reuses the validated buffer loaded by the local media store.</summary>
internal sealed class StoredAttachmentContent : IAttachmentContent
{
    private readonly byte[] _bytes;

    /// <summary>Takes ownership of a freshly loaded, validated buffer.</summary>
    internal StoredAttachmentContent(byte[] bytes, ImmutableArray<byte> contentHash)
    {
        _bytes = bytes;
        ContentHash = contentHash;
    }

    public long Length => _bytes.LongLength;

    public ImmutableArray<byte> ContentHash { get; }

    public Stream OpenRead() => new MemoryStream(_bytes, writable: false);
}
