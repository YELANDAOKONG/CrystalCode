using CrystalCode.Storage.Sessions.Entities;

namespace CrystalCode.Storage.Sessions;

/// <summary>
/// What the statistics read from one session: its header, reported reasoning, cache usage, and how
/// often each tool was called in the archive, children included. No transcript
/// text is loaded.
/// </summary>
public sealed record StoredSessionStats(
    SessionEntity Header,
    ReasoningTotalsEntity? ReasoningTotals,
    CacheTotalsEntity? CacheTotals,
    IReadOnlyList<CacheWriteEntity> CacheWrites,
    IReadOnlyList<ActivitySample> Activities,
    IReadOnlyList<CacheSampleEntity> CacheSamples,
    IReadOnlyDictionary<string, int> ToolCounts);
