using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>
/// One transcript item of the session or of one of its child sessions. A
/// message, tool call, tool result, and reasoning item share the row; the
/// columns a kind does not use are null.
/// </summary>
public sealed class TranscriptItemEntity : ISequenceRow
{
    public string SessionId { get; set; } = string.Empty;

    /// <summary>Empty for the session itself, the child id for a child session.</summary>
    public string ChildId { get; set; } = string.Empty;

    public TranscriptStream Stream { get; set; }

    public int Position { get; set; }

    public long Hash { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string? Role { get; set; }

    public string? Text { get; set; }

    public string? CallId { get; set; }

    public string? Name { get; set; }

    public string? Arguments { get; set; }

    public string? InputKind { get; set; }

    public string? Status { get; set; }

    public string? StateFormat { get; set; }

    /// <summary>Opaque provider reasoning state, stored as bytes.</summary>
    public byte[]? StateData { get; set; }

    public List<TranscriptContentPartEntity> Content { get; set; } = [];

    public List<ReasoningSegmentEntity> Segments { get; set; } = [];
}
