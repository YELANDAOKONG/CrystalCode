using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Events;
using CrystalCode.Storage.Sessions;

namespace CrystalCode.Engine.Sessions;

/// <summary>Called in session event order. Only immutable totals leave the event lock.</summary>
internal sealed class SessionMetricsTracker(SessionMetrics? initial = null, SessionActivityLedger? activities = null)
{
    private readonly HashSet<(Guid Invocation, string Call)> _rejected = [];
    private readonly Dictionary<(Guid Invocation, string Call), Pending> _tools = [];
    private readonly Dictionary<Guid, Pending> _agents = [];
    private readonly Dictionary<Guid, Pending> _rounds = [];
    private Pending? _turn;
    private Pending? _compaction;

    private sealed class Pending(TimeSpan start, ActivitySample sample)
    {
        public TimeSpan Start { get; } = start;
        public ActivitySample Sample { get; set; } = sample;
        public TimeSpan? Closed { get; set; }

        public ActivitySample Finish(TimeSpan now, string outcome) => Sample with
        {
            DurationTicks = ((Closed ?? now) - Start).Ticks,
            Outcome = outcome
        };
    }

    internal SessionMetrics Snapshot { get; private set; } = initial ?? new();
    internal string? TurnId => _turn?.Sample.TurnId;

    internal void Reject(Guid invocation, string call) => _rejected.Add((invocation, call));

    internal void RecordReasoning(Guid invocation, long tokens)
    {
        if (_rounds.TryGetValue(invocation, out var round))
        {
            round.Sample = round.Sample with { ReasoningTokens = checked((round.Sample.ReasoningTokens ?? 0) + tokens) };
        }
    }

    internal void StartTurn(TimeSpan now, string provider, string model, string mode)
    {
        _turn = new(now, new ActivitySample("turn", DateTimeOffset.UtcNow)
        {
            TurnId = Guid.NewGuid().ToString("N"), Scope = "Main", Provider = provider, Model = model, Name = mode
        });
    }

    internal void FinishTurn(string outcome, TimeSpan now)
    {
        if (_turn is not null)
        {
            activities?.Record(_turn.Finish(now, outcome));
            _turn = null;
        }

        _rejected.Clear();
        _tools.Clear();
        _rounds.Clear();
        _agents.Clear();
    }

    internal void Compacted(TimeSpan now, DateTimeOffset utc, long? before = null, long? after = null)
    {
        Snapshot = Snapshot with
        {
            Compactions = Snapshot.Compactions + 1,
            LastCompactionUtc = utc,
            LastCompactionTicks = (now - _compaction?.Start)?.Ticks
        };
        if (_compaction is not null)
        {
            activities?.Record(_compaction.Finish(now, "completed") with { BeforeTokens = before, AfterTokens = after });
            _compaction = null;
        }
    }

    internal void Observe(SessionEvent item, TimeSpan now)
    {
        var child = item as ChildEventReceived;
        var invocation = child?.InvocationId ?? Guid.Empty;
        ActivitySample Begin(string kind) => new(kind, DateTimeOffset.UtcNow)
        {
            TurnId = TurnId, ChildId = child?.ChildSessionId, Scope = child is null ? "Main" : "Child"
        };

        switch (child?.Event ?? item)
        {
            case ChildSessionChanged changed when changed.InvocationId != Guid.Empty:
                var agent = changed.Child;
                if (agent.Status == "queued")
                {
                    _agents[changed.InvocationId] = new(now, Begin("agent") with
                    {
                        Scope = "Child", ChildId = agent.Id, Name = agent.Agent,
                        Provider = agent.Model.Provider, Model = agent.Model.Model
                    });
                }
                else if (agent.Status != "running" && _agents.Remove(changed.InvocationId, out var run))
                {
                    activities?.Record(run.Finish(now, agent.Status));
                }
                break;
            case ModelRoundStarted:
                var owner = child is null ? _turn : _agents.GetValueOrDefault(invocation);
                _rounds[invocation] = new(now, Begin("round") with
                {
                    Provider = owner?.Sample.Provider, Model = owner?.Sample.Model, Retries = 0
                });
                break;
            case StreamReceived stream when _rounds.TryGetValue(invocation, out var active)
                && active.Sample.FirstTokenTicks is null && stream.StreamEvent is
                ChatTextDelta { Text.Length: > 0 } or ChatReasoningTextDelta { Text.Length: > 0 }
                or ChatToolCallDelta { NameDelta.Length: > 0 } or ChatToolCallDelta { ArgumentsDelta.Length: > 0 }:
                active.Sample = active.Sample with { FirstTokenTicks = (now - active.Start).Ticks };
                break;
            case RetryScheduled scheduled when _rounds.TryGetValue(invocation, out var retry) && retry.Closed is null:
                activities?.Record(Begin("retry") with
                {
                    Provider = retry.Sample.Provider, Model = retry.Sample.Model,
                    DurationTicks = scheduled.Attempt.Delay.Ticks, Outcome = "scheduled"
                });
                retry.Sample = retry.Sample with { Retries = retry.Sample.Retries + 1 };
                if (child is null)
                {
                    Snapshot = Snapshot with { Retries = Snapshot.Retries + 1 };
                }
                break;
            case ModelRoundClosed when _rounds.TryGetValue(invocation, out var closing):
                // Stop before the tool batch, even when the round settles much later.
                closing.Closed ??= now;
                break;
            case ModelRoundFinished finished when _rounds.Remove(invocation, out var round):
                var sample = round.Finish(now, finished.Reason) with
                {
                    InputTokens = finished.Usage?.InputTokenCount,
                    OutputTokens = finished.Usage?.OutputTokenCount,
                    ReasoningTokens = round.Sample.ReasoningTokens ?? finished.Usage?.ReasoningTokenCount
                };
                activities?.Record(sample);
                if (child is null)
                {
                    var timed = sample.DurationTicks > 0 && sample.OutputTokens.HasValue;
                    Snapshot = Snapshot with
                    {
                        FirstTokenTicks = sample.FirstTokenTicks,
                        RequestTicks = sample.DurationTicks,
                        OutputTokens = sample.OutputTokens,
                        TimedOutputTokens = Snapshot.TimedOutputTokens + (timed ? sample.OutputTokens.GetValueOrDefault() : 0),
                        TimedRequestTicks = Snapshot.TimedRequestTicks + (timed ? sample.DurationTicks.GetValueOrDefault() : 0)
                    };
                }
                break;
            case CompactionStarted started when child is null:
                _compaction = new(now, Begin("compaction") with { Purpose = started.Manual ? "manual" : "automatic" });
                break;
            case CompactionFinished finished when child is null && _compaction is not null:
                activities?.Record(_compaction.Finish(now, finished.Status));
                _compaction = null;
                break;
            case ToolCallsIssued issued:
                foreach (var call in issued.Calls)
                {
                    _tools[(invocation, call.CallId)] = new(now, Begin("tool") with { Name = call.Name });
                }
                break;
            case ToolResultsReceived batch:
                RecordTools(invocation, batch.Results, now);
                break;
            default:
                break;
        }
    }

    private void RecordTools(Guid invocation, IReadOnlyList<ToolResult> results, TimeSpan now)
    {
        var succeeded = 0;
        var rejected = 0;
        foreach (var result in results)
        {
            var key = (invocation, result.CallId);
            var denied = _rejected.Remove(key);
            var success = !denied && result.Status == ToolResultStatus.Success;
            if (denied)
            {
                rejected++;
            }
            else if (success)
            {
                succeeded++;
            }

            if (_tools.Remove(key, out var tool))
            {
                activities?.Record(tool.Finish(now, denied ? "rejected" : success ? "succeeded" : "failed"));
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
