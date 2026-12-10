using Crystal;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Last provider-reported usage snapshot and the summed turn total.
/// CTX and compaction use <see cref="Last"/> (one model round). <see cref="Build"/>
/// stays the sum of rounds for turn accounting, including reported reasoning.
/// </summary>
public sealed class UsageAccumulator
{
    private bool _complete = true;
    private TokenUsage? _total;

    public TokenUsage? Last { get; private set; }

    public void Add(TokenUsage? usage)
    {
        if (usage is null)
        {
            _complete = false;
            return;
        }

        Last = usage;
        _total = SessionLedger.Add(_total, usage);
    }

    public void Clear()
    {
        _complete = true;
        _total = null;
        Last = null;
    }

    public TokenUsage? Build() => _complete ? _total : null;

    public TokenUsage? Preview(TokenUsage? currentRoundUsage)
    {
        if (!_complete || currentRoundUsage is null)
        {
            return Build();
        }

        return SessionLedger.Add(_total, currentRoundUsage);
    }
}
