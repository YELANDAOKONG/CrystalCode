using System.Collections.Immutable;

namespace CrystalCode.Engine.Files.Interfaces;

/// <summary>Stable bytes from a previously authorized and validated attachment.</summary>
internal interface IAttachmentContent
{
    long Length { get; }

    /// <summary>The SHA-256 digest of the bytes returned by each reader.</summary>
    ImmutableArray<byte> ContentHash { get; }

    /// <summary>Returns a new read-only stream at the beginning. The caller owns the reader.</summary>
    Stream OpenRead();
}
