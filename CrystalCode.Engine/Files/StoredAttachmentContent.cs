using System.Collections.Immutable;
using System.Runtime.InteropServices;

using CrystalCode.Engine.Files.Interfaces;

namespace CrystalCode.Engine.Files;

/// <summary>Reuses the validated buffer loaded by the local media store.</summary>
internal sealed class StoredAttachmentContent : IAttachmentContent
{
    private readonly ReadOnlyMemory<byte> _bytes;

    /// <summary>Takes ownership of a freshly loaded, validated buffer.</summary>
    internal StoredAttachmentContent(ReadOnlyMemory<byte> bytes, ImmutableArray<byte> contentHash)
    {
        _bytes = bytes;
        ContentHash = contentHash;
    }

    public long Length => _bytes.Length;

    public ImmutableArray<byte> ContentHash { get; }

    public Stream OpenRead() =>
        MemoryMarshal.TryGetArray(_bytes, out var bytes)
            ? new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false)
            : new MemoryStream(_bytes.ToArray(), writable: false);
}
