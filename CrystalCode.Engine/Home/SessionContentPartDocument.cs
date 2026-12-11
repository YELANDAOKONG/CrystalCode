using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Home;

/// <summary>One literal text fragment or attachment reference in a saved message.</summary>
public sealed record SessionContentPartDocument
{
    public string? Text { get; init; }

    public ResourceKind? AttachmentKind { get; init; }

    public int? AttachmentNumber { get; init; }
}
