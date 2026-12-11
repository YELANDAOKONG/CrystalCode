using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>
/// An attachment a transcript marker refers to. The bytes live in the media store.
/// Document names and remote media URIs are stored independently.
/// </summary>
public sealed class AttachmentEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public string ChildId { get; set; } = string.Empty;

    public int Position { get; set; }

    public int Number { get; set; }

    public required string Kind { get; set; }

    public string MimeType { get; set; } = string.Empty;

    public string? ContentHash { get; set; }

    public string? FileName { get; set; }

    public string? Uri { get; set; }
}
