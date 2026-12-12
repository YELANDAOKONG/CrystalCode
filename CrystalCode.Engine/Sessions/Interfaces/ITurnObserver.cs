using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Compaction;

namespace CrystalCode.Engine.Sessions.Interfaces;

/// <summary>
/// Receives stream deltas, retry waits, tool calls, tool results, and usage updates for display.
/// </summary>
public interface ITurnObserver
{
    void OnStreamEvent(ChatStreamEvent streamEvent);

    void OnRetry(SessionRetryAttempt attempt);

    void OnModelRoundClosed();

    void OnModelRoundStarted() { }

    void OnModelRoundFinished(string reason, TokenUsage? usage) { }

    void OnToolCalls(IReadOnlyList<ToolCall> calls);

    void OnToolResults(IReadOnlyList<ToolResult> results);

    void OnUsageUpdated(TokenUsage? contextUsage, TokenUsage? turnCumulativeUsage = null);

    /// <summary>Reports the last known reasoning count once for a settled request attempt.</summary>
    void OnReasoningUsed(long tokens) { }

    /// <summary>Reports logical calls reserved in this turn, excluding retries.</summary>
    void OnCallCountsUpdated(int modelCalls, int toolCalls) { }

    void OnContextEstimated(int tokens) { }

    /// <summary>
    /// A finished round reported usage. The host sizes later compaction checks
    /// from this report plus the items added after it.
    /// </summary>
    void OnContextAnchored(ContextAnchor anchor) { }

    void OnFault(string message);

    void OnFault(Exception exception) => OnFault(exception.Message);
}
