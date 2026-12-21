using CrystalCode.Storage.Sessions.Entities;

namespace CrystalCode.Storage.Sessions;

/// <summary>
/// A whole session as it is stored: the header row and every row that belongs
/// to it. Row keys (<c>SessionId</c>, <c>ChildId</c>, <c>Stream</c>, and
/// positions) are filled by the database on save and ignored on input, so the
/// caller supplies content and order only.
/// </summary>
public sealed class StoredSession
{
    public required SessionEntity Header { get; init; }

    public IReadOnlyList<AccessRuleEntity> Access { get; init; } = [];

    public IReadOnlyList<DisabledToolEntity> DisabledTools { get; init; } = [];

    public IReadOnlyList<TranscriptItemEntity> Items { get; init; } = [];

    public IReadOnlyList<TranscriptItemEntity> Archive { get; init; } = [];

    public IReadOnlyList<AttachmentEntity> Attachments { get; init; } = [];

    public IReadOnlyList<TodoEntity> Todos { get; init; } = [];

    public IReadOnlyList<StoredChild> Children { get; init; } = [];

    public IReadOnlyList<ActivitySample> Activities { get; init; } = [];

    public SessionMetricsEntity? Metrics { get; init; }

    public ReasoningTotalsEntity? ReasoningTotals { get; init; }

    public CacheTotalsEntity? CacheTotals { get; init; }

    public IReadOnlyList<CacheWriteEntity> CacheWrites { get; init; } = [];

    public IReadOnlyList<CacheSampleEntity> CacheSamples { get; init; } = [];

    public StoredPursuit? Pursuit { get; init; }
}
