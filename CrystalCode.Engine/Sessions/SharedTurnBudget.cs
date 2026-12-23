using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Sessions;

/// <summary>One atomic budget shared by parent and every text or image child run.</summary>
public sealed class SharedTurnBudget
{
    private readonly object _gate = new();
    private readonly TurnLimits _limits;
    private readonly Action<SharedTurnBudget>? _changed;
    private int _modelCalls;
    private int _toolCalls;

    public SharedTurnBudget(TurnLimits limits) : this(limits, null)
    {
    }

    internal SharedTurnBudget(TurnLimits limits, Action<SharedTurnBudget>? changed)
    {
        ArgumentNullException.ThrowIfNull(limits);
        _limits = limits;
        _changed = changed;
    }

    internal int ModelCalls
    {
        get { lock (_gate) { return _modelCalls; } }
    }

    internal int ToolCalls
    {
        get { lock (_gate) { return _toolCalls; } }
    }

    internal TurnBudgetChanged Snapshot()
    {
        lock (_gate)
        {
            return new(_limits.MaximumModelCalls is int model ? (_modelCalls, model) : null,
                _limits.MaximumToolCalls is int tool ? (_toolCalls, tool) : null);
        }
    }

    public bool TryModelCall()
    {
        lock (_gate)
        {
            if (_limits.MaximumModelCalls is int max && _modelCalls >= max)
            {
                return false;
            }
            _modelCalls++;
        }
        if (_limits.MaximumModelCalls.HasValue)
        {
            _changed?.Invoke(this);
        }
        return true;
    }

    public bool TryToolBatch(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        lock (_gate)
        {
            if (_limits.MaximumToolCalls is int max && count > max - _toolCalls)
            {
                return false;
            }
            _toolCalls = checked(_toolCalls + count);
        }
        if (count > 0 && _limits.MaximumToolCalls.HasValue)
        {
            _changed?.Invoke(this);
        }
        return true;
    }
}
