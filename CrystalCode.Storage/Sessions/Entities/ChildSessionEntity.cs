using CrystalCode.Storage.Sessions.Interfaces;

namespace CrystalCode.Storage.Sessions.Entities;

/// <summary>
/// One child Agent session embedded in its parent. Its transcript, todos, and
/// images are rows of the shared tables, keyed by <see cref="ChildId"/>.
/// </summary>
public sealed class ChildSessionEntity : ISessionOwned
{
    public string SessionId { get; set; } = string.Empty;

    public string ChildId { get; set; } = string.Empty;

    public int Position { get; set; }

    public string ParentCallId { get; set; } = string.Empty;

    public string Agent { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public string Status { get; set; } = string.Empty;

    public string? StopReason { get; set; }

    public string SystemPrompt { get; set; } = string.Empty;

    public DateTimeOffset? PromptClock { get; set; }

    public string? ModelProvider { get; set; }

    public string? ModelName { get; set; }

    public string? ModelThinking { get; set; }

    public int? ModelContext { get; set; }

    public string? ModelTier { get; set; }

    public string? ModelSpeed { get; set; }

    /// <summary>True when the child has its own compaction model. Only one level is kept.</summary>
    public bool HasCompactionModel { get; set; }

    public string? CompactionProvider { get; set; }

    public string? CompactionName { get; set; }

    public string? CompactionThinking { get; set; }

    public int? CompactionContext { get; set; }

    public string? CompactionTier { get; set; }

    public string? CompactionSpeed { get; set; }

    public int ModelCalls { get; set; }

    public int ToolCalls { get; set; }

    public long? UsageInputTokens { get; set; }

    public long? UsageOutputTokens { get; set; }

    public long? UsageReasoningTokens { get; set; }

    public long? CumulativeInputTokens { get; set; }

    public long? CumulativeOutputTokens { get; set; }

    public long? CumulativeReasoningTokens { get; set; }
}
