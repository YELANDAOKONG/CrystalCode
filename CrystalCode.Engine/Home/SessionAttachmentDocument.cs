namespace CrystalCode.Engine.Home;

/// <summary>One persisted attachment referenced by a transcript marker.</summary>
public sealed record SessionAttachmentDocument
{
    public int Number { get; init; }

    public string? MimeType { get; init; }

    public byte[]? Data { get; init; }

    public string? ContentHash { get; init; }

    public string? FileName { get; init; }

    public string? Uri { get; init; }
}
