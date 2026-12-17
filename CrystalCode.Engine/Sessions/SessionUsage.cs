using Crystal;

using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Sessions;

/// <summary>Combines live parent and child usage without counting settled children twice.</summary>
internal sealed class SessionUsage(SessionEvents events)
{
    private readonly object _usageGate = new();
    private TokenUsage? _childTurnUsage;
    private bool _childUsageComplete = true;
    private TokenUsage? _parentTurnUsage;
    private long? _reportedReasoningTokens;
    private readonly Dictionary<Guid, TokenUsage?> _childLiveUsage = [];
    private int _childModelCalls;
    private int _childToolCalls;
    private TokenUsage? _shownUsage;
    private TokenUsage? _shownCumulative;
    private TokenUsage? _turnCumulativeBaseline;

    private int _contextWindow;

    public void StartTurn(int contextWindow)
    {
        lock (_usageGate)
        {
            _contextWindow = contextWindow;
            _turnCumulativeBaseline = _shownCumulative;
            _childModelCalls = 0;
            _childToolCalls = 0;
            _childTurnUsage = null;
            _childUsageComplete = true;
            _parentTurnUsage = null;
            _childLiveUsage.Clear();
        }
    }

    public TokenUsage? CheckpointTotal(SessionLedger ledger)
    {
        lock (_usageGate)
        {
            return _parentTurnUsage is not null && (ledger.ModelCalls == 0 || ledger.CumulativeUsage is not null)
                ? SessionLedger.Add(ledger.CumulativeUsage, _parentTurnUsage) : null;
        }
    }

    public void RecordChild(TurnResult result, int extraModelCalls, TokenUsage? summaryUsage)
    {
        lock (_usageGate)
        {
            _childModelCalls += result.ModelCallCount + extraModelCalls;
            _childToolCalls += result.ToolCallCount;
            if (result.ModelCallCount > 0 && result.AccumulatedUsage is null
                || extraModelCalls > 0 && summaryUsage is null)
            {
                _childUsageComplete = false;
            }
            if (result.AccumulatedUsage is not null)
            {
                _childTurnUsage = SessionLedger.Add(_childTurnUsage, result.AccumulatedUsage);
            }
            if (summaryUsage is not null)
            {
                _childTurnUsage = SessionLedger.Add(_childTurnUsage, summaryUsage);
            }
        }
    }

    public TurnResult IncludeChildren(TurnResult result)
    {
        lock (_usageGate)
        {
            if (_childModelCalls == 0)
            {
                return result;
            }

            var accumulated = _childUsageComplete && result.AccumulatedUsage is not null && _childTurnUsage is not null
                ? SessionLedger.Add(result.AccumulatedUsage, _childTurnUsage) : null;
            return new TurnResult(result.StopReason, checked(result.ModelCallCount + _childModelCalls),
                checked(result.ToolCallCount + _childToolCalls), result.Usage, result.Transcript, accumulated);
        }
    }

    public void UpdateParent(TokenUsage? contextUsage, TokenUsage? turnCumulativeUsage)
    {
        TokenUsage? usage;
        TokenUsage? cumulative;
        lock (_usageGate)
        {
            usage = contextUsage ?? _shownUsage;
            _parentTurnUsage = turnCumulativeUsage;
            cumulative = LiveCumulativeUsage();
        }

        ShowUsage(usage, cumulative, _contextWindow, interim: true);
    }

    private TokenUsage? LiveCumulativeUsage()
    {
        var cumulative = _turnCumulativeBaseline;
        if (_parentTurnUsage is not null)
        {
            cumulative = SessionLedger.Add(cumulative, _parentTurnUsage);
        }
        foreach (var usage in _childLiveUsage.Values)
        {
            if (usage is null)
            {
                return null;
            }
            cumulative = SessionLedger.Add(cumulative, usage);
        }
        return cumulative;
    }

    public void UpdateChildUsage(Guid id, TokenUsage? usage)
    {
        TokenUsage? cumulative;
        TokenUsage? context;
        lock (_usageGate)
        {
            _childLiveUsage[id] = usage;
            cumulative = LiveCumulativeUsage();
            context = _shownUsage;
        }
        ShowUsage(context, cumulative, _contextWindow, interim: true);
    }

    public long? ReasoningTokens
    {
        get
        {
            lock (_usageGate)
            {
                return _reportedReasoningTokens;
            }
        }
        set
        {
            lock (_usageGate)
            {
                _reportedReasoningTokens = value;
            }
        }
    }

    public void RecordReasoning(long? tokens)
    {
        if (tokens is { } count)
        {
            lock (_usageGate)
            {
                _reportedReasoningTokens = checked(_reportedReasoningTokens.GetValueOrDefault() + count);
            }
        }
    }

    public TokenUsage? ShownUsage()
    {
        lock (_usageGate)
        {
            return _shownUsage;
        }
    }

    public TokenUsage? ShownCumulative()
    {
        lock (_usageGate)
        {
            return _shownCumulative;
        }
    }

    public void SetShown(TokenUsage? usage, TokenUsage? cumulativeUsage)
    {
        lock (_usageGate)
        {
            _shownUsage = usage;
            _shownCumulative = cumulativeUsage;
        }
    }

    public void ShowUsage(TokenUsage? usage, TokenUsage? cumulativeUsage, int contextWindow, bool interim = false)
    {
        SetShown(usage, cumulativeUsage);
        events.Publish(new UsageChanged(usage, cumulativeUsage, contextWindow, interim));
    }
}
