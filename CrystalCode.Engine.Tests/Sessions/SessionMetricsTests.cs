using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tests.Home;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionMetricsTests
{
    [Fact]
    public void Rates_ExcludeToolTimeAndWeightByMeasuredDuration()
    {
        var tracker = new SessionMetricsTracker();
        void At(int seconds, SessionEvent item) => tracker.Observe(item, TimeSpan.FromSeconds(seconds));

        At(0, new ModelRoundStarted());
        At(1, new RetryScheduled(new(1, "retry", TimeSpan.Zero)));
        At(2, new StreamReceived(new ChatTextDelta(0, 0, ChatRole.Assistant, "text")));
        At(3, new StreamReceived(new ChatTextDelta(0, 0, ChatRole.Assistant, "more")));
        At(4, new ModelRoundClosed());
        At(28, new ModelRoundFinished("completed", new TokenUsage(5, 40)));
        Assert.Equal(TimeSpan.FromSeconds(2).Ticks, tracker.Snapshot.FirstTokenTicks);
        Assert.Equal(TimeSpan.FromSeconds(4).Ticks, tracker.Snapshot.RequestTicks);
        Assert.Equal(10d, tracker.Snapshot.GetOutputRate());
        Assert.Equal(1, tracker.Snapshot.Retries);

        At(30, new ModelRoundStarted());
        At(31, new ModelRoundClosed());
        At(31, new ModelRoundFinished("completed", new TokenUsage(1, 20)));
        Assert.Null(tracker.Snapshot.FirstTokenTicks);
        Assert.Equal(20d, tracker.Snapshot.GetOutputRate());
        Assert.Equal(12d, tracker.Snapshot.GetAverageRate());

        At(32, new ModelRoundStarted());
        At(35, new ModelRoundFinished("failed", null));
        Assert.Null(tracker.Snapshot.GetOutputRate());
        Assert.Equal(12d, tracker.Snapshot.GetAverageRate());
    }

    [Fact]
    public void Outcomes_IsolateChildDecisionsAndCountOnlyReturnedResults()
    {
        var tracker = new SessionMetricsTracker();
        Assert.Null(tracker.Snapshot.GetSuccessRate());
        var child = Guid.NewGuid();
        tracker.Reject(child, "same");
        tracker.Reject(Guid.Empty, "unfinished");
        tracker.Observe(new ToolResultsReceived([
            new ToolResult("same", "ok", ToolResultStatus.Success),
            new ToolResult("other", "error", ToolResultStatus.Failure)
        ]), TimeSpan.Zero);
        tracker.Observe(new ChildEventReceived("child", child, new ToolResultsReceived([
            new ToolResult("same", "declined", ToolResultStatus.Failure),
            new ToolResult("another", "done", ToolResultStatus.Success)
        ])), TimeSpan.Zero);
        Assert.Equal(2, tracker.Snapshot.Succeeded);
        Assert.Equal(1, tracker.Snapshot.Failed);
        Assert.Equal(1, tracker.Snapshot.Rejected);
        Assert.Equal(50d, tracker.Snapshot.GetSuccessRate());
    }

    [Theory]
    [InlineData(SessionStorageKind.Json)]
    [InlineData(SessionStorageKind.Sqlite)]
    public void Store_RoundTripsMetricsAndForkStartsFresh(SessionStorageKind kind)
    {
        using var home = new TemporaryHome();
        var store = new SessionStore(home.Home, new SessionStorageOptions(kind));
        var metrics = new SessionMetrics
        {
            FirstTokenTicks = 2, RequestTicks = 12, OutputTokens = 5, TimedRequestTicks = 100, TimedOutputTokens = 42,
            Compactions = 3, LastCompactionUtc = DateTimeOffset.UtcNow, LastCompactionTicks = 70,
            Succeeded = 7, Failed = 2, Rejected = 1, Retries = 2
        };
        var document = new SessionDocument
        {
            Id = "metrics", Workspace = home.Root, Metrics = metrics,
            Items = [new() { Kind = "message", Role = "user", Text = "test" }]
        };
        store.Save(document);
        Assert.True(store.TryLoad("metrics", out var saved));
        Assert.Equal(metrics, saved.Metrics);
        Assert.Null(SessionFork.Create(saved, "fork", home.Root, DateTimeOffset.UtcNow).Metrics);
        saved.Metrics = metrics with { Compactions = 4 };
        store.Save(saved);
        Assert.True(store.TryLoad("metrics", out var updated));
        Assert.Equal(saved.Metrics, updated.Metrics);
    }
}
