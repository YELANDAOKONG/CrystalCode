using Xunit;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SharedTurnBudgetTests
{
    [Fact]
    public void Reservations_ReportFiniteLimitsAndDoNotRepublishAfterTheTurnEnds()
    {
        var observer = new RecordingSessionObserver();
        var events = new SessionEvents(observer, new SessionRecall());
        var budget = new SharedTurnBudget(new TurnLimits(2, null, null), events.PublishTurnBudget);
        events.StartTurnBudget(budget);
        Assert.True(budget.TryToolBatch(10));
        Assert.True(budget.TryModelCall());
        events.FinishTurnBudget();
        Assert.True(budget.TryModelCall());
        Assert.False(budget.TryModelCall());

        Assert.Equal([new TurnBudgetChanged((0, 2), null), new TurnBudgetChanged((1, 2), null),
            new TurnBudgetChanged(null, null)], observer.Events.OfType<TurnBudgetChanged>());
    }
}
