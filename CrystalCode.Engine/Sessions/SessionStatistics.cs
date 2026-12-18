using Crystal;

namespace CrystalCode.Engine.Sessions;

/// <summary>Current session counters and measurements, independent of conversation history.</summary>
public sealed record SessionStatistics(
    string SessionId,
    DateTimeOffset StartedUtc,
    int Turns,
    int ModelCalls,
    int ToolCalls,
    int ContextWindow,
    int? EstimatedContextTokens,
    TokenUsage? LastRequest,
    TokenUsage? Cumulative,
    long? ReportedReasoningTokens,
    SessionCacheUsage? LastRequestCache,
    SessionCacheUsage? SessionCache,
    SessionMetrics Metrics)
{
    public long? UsedTokens => EstimatedContextTokens ?? LastRequest?.TotalTokenCount;
    public long? RemainingTokens => ContextWindow > 0 && UsedTokens is { } used
        ? Math.Max(0, ContextWindow - used) : null;
    public decimal? UsedPercent => ContextWindow > 0 && UsedTokens is { } used
        ? Math.Clamp(100m * used / ContextWindow, 0m, 100m) : null;
    public decimal? RemainingPercent => 100m - UsedPercent;
}
