using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Sessions;

/// <summary>Called in session event order. Only immutable totals leave the event lock.</summary>
internal sealed class SessionMetricsTracker(SessionMetrics? initial = null)
{
    private readonly HashSet<(Guid Invocation, string Call)> _rejected = [];
    private TimeSpan? _started;
    private TimeSpan? _first;
    private TimeSpan? _closed;
    private TimeSpan? _compaction;

    internal SessionMetrics Snapshot { get; private set; } = initial ?? new();

    internal void Reject(Guid invocation, string call) => _rejected.Add((invocation, call));

    internal void Compacted(TimeSpan now, DateTimeOffset utc)
    {
        Snapshot = Snapshot with
        {
            Compactions = Snapshot.Compactions + 1,
            LastCompactionUtc = utc,
            LastCompactionTicks = (now - _compaction)?.Ticks
        };
        _compaction = null;
    }

    internal void Observe(SessionEvent item, TimeSpan now)
    {
        switch (item)
        {
            case ModelRoundStarted:
                _started = now;
                _first = null;
                _closed = null;
                break;
            case StreamReceived stream when _started.HasValue && !_first.HasValue && stream.StreamEvent is
                ChatTextDelta { Text.Length: > 0 } or ChatReasoningTextDelta { Text.Length: > 0 }
                or ChatToolCallDelta { NameDelta.Length: > 0 } or ChatToolCallDelta { ArgumentsDelta.Length: > 0 }:
                _first = now;
                break;
            case RetryScheduled when _started.HasValue && !_closed.HasValue:
                Snapshot = Snapshot with { Retries = Snapshot.Retries + 1 };
                break;
            case ModelRoundClosed when _started.HasValue:
                // A round can finish after a slow tool batch. Stop the clock before execution.
                _closed ??= now;
                break;
            case ModelRoundFinished finished when _started is { } start:
                var ticks = ((_closed ?? now) - start).Ticks;
                var output = finished.Usage?.OutputTokenCount;
                var timed = ticks > 0 && output.HasValue;
                Snapshot = Snapshot with
                {
                    FirstTokenTicks = (_first - start)?.Ticks,
                    RequestTicks = ticks,
                    OutputTokens = output,
                    TimedOutputTokens = Snapshot.TimedOutputTokens + (timed ? output.GetValueOrDefault() : 0),
                    TimedRequestTicks = Snapshot.TimedRequestTicks + (timed ? ticks : 0)
                };
                _started = null;
                break;
            case CompactionStarted:
                _compaction = now;
                break;
            case ToolResultsReceived batch:
                RecordTools(Guid.Empty, batch.Results);
                break;
            case ChildEventReceived { Event: ToolResultsReceived childBatch } child:
                RecordTools(child.InvocationId, childBatch.Results);
                break;
            case TurnFinished:
                _rejected.Clear();
                break;
        }
    }

    private void RecordTools(Guid invocation, IReadOnlyList<ToolResult> results)
    {
        var succeeded = 0;
        var rejected = 0;
        foreach (var result in results)
        {
            if (_rejected.Remove((invocation, result.CallId)))
            {
                rejected++;
            }
            else if (result.Status == ToolResultStatus.Success)
            {
                succeeded++;
            }
        }
        Snapshot = Snapshot with
        {
            Succeeded = Snapshot.Succeeded + succeeded,
            Rejected = Snapshot.Rejected + rejected,
            Failed = Snapshot.Failed + results.Count - succeeded - rejected
        };
    }
}
