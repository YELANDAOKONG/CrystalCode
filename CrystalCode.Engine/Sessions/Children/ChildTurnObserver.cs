using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions.Children;

internal sealed class ChildTurnObserver(
    Action<SessionEvent> publish,
    Action<TokenUsage?, TokenUsage?>? usage = null,
    Action<int>? estimated = null,
    Action? toolsCompleted = null,
    Action<ContextAnchor>? anchored = null,
    Action<int, int>? callCounts = null,
    Action<long>? reasoningUsed = null) : ITurnObserver
{
    public void OnStreamEvent(ChatStreamEvent streamEvent) => publish(new StreamReceived(streamEvent));
    public void OnRetry(SessionRetryAttempt attempt) => publish(new RetryScheduled(attempt));
    public void OnModelRoundStarted() => publish(new ModelRoundStarted());
    public void OnModelRoundFinished(string reason, TokenUsage? usage) => publish(new ModelRoundFinished(reason, usage));
    public void OnModelRoundClosed() => publish(new ModelRoundClosed());
    public void OnToolCalls(IReadOnlyList<ToolCall> calls) => publish(new ToolCallsIssued(calls));
    public void OnToolResults(IReadOnlyList<ToolResult> results)
    {
        publish(new ToolResultsReceived(results));
        toolsCompleted?.Invoke();
    }
    public void OnContextEstimated(int tokens)
    {
        estimated?.Invoke(tokens);
        publish(new ContextEstimated(tokens));
    }

    public void OnContextAnchored(ContextAnchor anchor) => anchored?.Invoke(anchor);

    public void OnCallCountsUpdated(int modelCalls, int toolCalls) => callCounts?.Invoke(modelCalls, toolCalls);

    public void OnFault(string message) => publish(new ErrorWritten(message));

    public void OnFault(Exception exception)
    {
        var failure = SessionRetry.DescribeFailure(exception);
        publish(new ErrorWritten(failure.Summary) { Failure = failure });
    }
    public void OnUsageUpdated(TokenUsage? contextUsage, TokenUsage? turnCumulativeUsage = null) =>
        usage?.Invoke(contextUsage, turnCumulativeUsage);

    public void OnReasoningUsed(long tokens) => reasoningUsed?.Invoke(tokens);
}
