namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>
/// One saved session. Everything a session list or a resume picker needs is a
/// column here, so listing never reads a transcript.
/// </summary>
public sealed class SessionEntity
{
    public string Id { get; set; } = string.Empty;

    public string? Workspace { get; set; }

    public bool PlanMode { get; set; }

    /// <summary>Custom mode name. Null means Plan or Work, chosen by <see cref="PlanMode"/>.</summary>
    public string? Mode { get; set; }

    public bool AttachmentMarkersTagged { get; set; }

    public DateTimeOffset? CreatedUtc { get; set; }

    public DateTimeOffset? UpdatedUtc { get; set; }

    public int UserTurns { get; set; }

    public int ModelCalls { get; set; }

    public int ToolCalls { get; set; }

    /// <summary>Rows in the live transcript. A session with none is not resumable.</summary>
    public int ItemCount { get; set; }

    /// <summary>The first user message, whitespace collapsed, or empty when there is none.</summary>
    public string FirstUserText { get; set; } = string.Empty;

    public string? Topic { get; set; }

    public string? Source { get; set; }

    public string? Category { get; set; }

    public string? TopicSource { get; set; }

    /// <summary>The last usage snapshot. All three are null when none was recorded.</summary>
    public long? UsageInputTokens { get; set; }

    public long? UsageOutputTokens { get; set; }

    public long? UsageReasoningTokens { get; set; }

    public long? CumulativeInputTokens { get; set; }

    public long? CumulativeOutputTokens { get; set; }

    public long? CumulativeReasoningTokens { get; set; }
}
