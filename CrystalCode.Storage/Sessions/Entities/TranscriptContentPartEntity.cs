using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>One ordered content part belonging to a transcript item.</summary>
public sealed class TranscriptContentPartEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public string ChildId { get; set; } = string.Empty;

    public TranscriptStream Stream { get; set; }

    public int ItemPosition { get; set; }

    public int Position { get; set; }

    public string? Text { get; set; }

    public string? AttachmentKind { get; set; }

    public int? AttachmentNumber { get; set; }
}
