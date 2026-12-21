using System.Collections.Immutable;
using System.Text.Json.Serialization;

using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Storage.Sessions;

namespace CrystalCode.Engine.Home;

/// <summary>
/// Session interchange model used by the JSON backend and by the session
/// converter. SQLite stores the same values in typed relational rows.
/// </summary>
public sealed class SessionDocument
{
    public string? Id { get; set; }

    public string? Workspace { get; set; }

    public bool PlanMode { get; set; }

    /// <summary>
    /// Custom mode name. Null means Plan or Work, chosen by <see cref="PlanMode"/>.
    /// </summary>
    public string? Mode { get; set; }

    public IReadOnlyList<DirectoryAccess> Access { get; set; } = [];

    /// <summary>
    /// Built-in tools disabled for this session only. Null means none.
    /// </summary>
    public BuiltInToolDisablementDocument? DisabledBuiltInTools { get; set; }

    public DateTimeOffset? CreatedUtc { get; set; }

    public DateTimeOffset? UpdatedUtc { get; set; }

    public List<SessionItemDocument> Items { get; set; } = [];

    /// <summary>
    /// Operator history. Null means a session saved before the archive existed;
    /// the host then copies <see cref="Items"/>.
    /// </summary>
    public List<SessionItemDocument>? Archive { get; set; }

    [JsonRequired]
    public List<SessionAttachmentDocument> Attachments { get; set; } = [];

    public List<ChildSessionDocument> Children { get; set; } = [];

    public bool AttachmentMarkersTagged { get; set; }

    public List<SessionTodoDocument> Todos { get; set; } = [];

    public int UserTurns { get; set; }

    public int ModelCalls { get; set; }

    public int ToolCalls { get; set; }

    public ImmutableList<ActivitySample> Activities { get; set; } = [];

    public SessionMetrics? Metrics { get; set; }

    public SessionUsageDocument? Usage { get; set; }

    public SessionUsageDocument? CumulativeUsage { get; set; }

    /// <summary>Null for documents saved before reasoning was tracked separately.</summary>
    public SessionReasoningStats? ReasoningStats { get; set; }

    /// <summary>Cache usage reported by requests sent from this session.</summary>
    public SessionCacheUsage? CacheUsage { get; set; }

    /// <summary>Dated reports used by time-limited cache statistics.</summary>
    public ImmutableList<SessionCacheUsageSample>? CacheUsageSamples { get; set; }

    /// <summary>
    /// Short session name. Null means none yet; an older session has none and
    /// lists by its first user message.
    /// </summary>
    public string? Topic { get; set; }

    public string? Source { get; set; }

    public string? Category { get; set; }

    /// <summary>
    /// <c>model</c> when topic naming wrote <see cref="Topic"/>, <c>operator</c>
    /// when <c>/topic</c> set it. An operator topic is never replaced automatically.
    /// </summary>
    public string? TopicSource { get; set; }

    /// <summary>The pursued objective and why it is not running. Null means none.</summary>
    public PursueDocument? Pursue { get; set; }
}
