using Crystal;

using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionUsageTests
{
    [Fact]
    public void ChildUpdatesReplaceEarlierEstimatesAndResetAtTurnStart()
    {
        var usage = new SessionUsage(new SessionEvents(new RecordingSessionObserver(), new SessionRecall()));
        usage.SetShown(null, new TokenUsage(100, 10));
        usage.StartTurn(4096);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        usage.UpdateParent(new TokenUsage(10, 1), new TokenUsage(20, 2));
        usage.UpdateChildUsage(first, new TokenUsage(40, 4));
        usage.UpdateChildUsage(second, null);
        Assert.Null(usage.ShownCumulative());

        usage.UpdateChildUsage(first, new TokenUsage(50, 5));
        usage.UpdateChildUsage(second, new TokenUsage(30, 3));
        Assert.Equal(200, usage.ShownCumulative()?.InputTokenCount);
        Assert.Equal(10, usage.ShownUsage()?.InputTokenCount);
        usage.StartTurn(4096);
        usage.UpdateParent(null, new TokenUsage(5, 1));
        Assert.Equal(205, usage.ShownCumulative()?.InputTokenCount);
    }

    [Fact]
    public void MissingSummaryUsagePreservesCallsAndInvalidatesTotal()
    {
        var usage = new SessionUsage(new SessionEvents(new RecordingSessionObserver(), new SessionRecall()));
        usage.StartTurn(4096);
        var turn = new TurnResult(TurnStopReason.Completed, 2, 1, null, [], new TokenUsage(12, 3));
        usage.RecordChild(turn, 1, null);
        var reported = usage.IncludeChildren(turn);

        Assert.Equal(5, reported.ModelCallCount);
        Assert.Equal(2, reported.ToolCallCount);
        Assert.Null(reported.AccumulatedUsage);
        usage.StartTurn(4096);
        Assert.Same(turn, usage.IncludeChildren(turn));
    }
}
