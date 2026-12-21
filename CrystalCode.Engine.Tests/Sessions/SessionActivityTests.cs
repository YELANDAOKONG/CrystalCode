using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Plugins.Clients;
using CrystalCode.Storage.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionActivityTests
{
    [Theory]
    [InlineData(SessionStorageKind.Json)]
    [InlineData(SessionStorageKind.Sqlite)]
    public async Task Requests_PersistAcrossTurnsAndResumeWithoutDuplicatingReports(SessionStorageKind kind)
    {
        var storage = new SessionStorageOptions(kind);
        ChatStreamEvent[] reply =
        [
            new ChatTextDelta(0, 0, ChatRole.Assistant, "done"),
            new ChatCandidateCompleted(0, FinishReason.Stop)
        ];
        using var session = new HeadlessSession(new ScriptedStreamingClient(reply, reply),
            settings: HeadlessSession.ScriptedSettings().WithSessionStorage(storage),
            observeRequest: context => context.ReportUsage(new ProviderRequestUsage(2, 15, 0, null, 7)));
        await session.Session.StartAsync(CancellationToken.None);
        var id = session.Session.SessionId;
        await session.RunTurnAsync("first");
        await session.Session.SubmitAsync("/clear", CancellationToken.None);
        await session.Session.SubmitAsync($"/resume {id}", CancellationToken.None);
        await session.RunTurnAsync("second");
        var store = new SessionStore(session.Home, storage);
        Assert.True(store.TryLoad(id, out var saved));
        Assert.Single(saved.Activities, sample => sample.Kind == "session" && sample.Outcome == "created");
        Assert.Single(saved.Activities, sample => sample.Kind == "session" && sample.Outcome == "resumed");
        var turns = saved.Activities.Where(sample => sample.Kind != "session").GroupBy(sample => sample.TurnId).ToList();
        Assert.Equal(2, turns.Count);
        foreach (var turn in turns)
        {
            Assert.NotNull(turn.Key);
            Assert.Single(turn, sample => sample.Kind == "turn");
            Assert.Single(turn, sample => sample.Kind == "round");
            var request = Assert.Single(turn, sample => sample.Kind == "request");
            Assert.Equal("Main", request.Scope);
            Assert.Equal("Turn", request.Purpose);
            Assert.Equal(2, request.HttpAttempts);
            Assert.Equal(0, request.OutputTokens);
            Assert.Null(request.ReasoningTokens);
            Assert.True(request.DurationTicks >= 0);
        }

        var projection = Assert.Single(store.ReadForStats(null), pair => pair.Id == id).Document;
        Assert.Equal(saved.Activities.ToArray(), projection.Activities.ToArray());
        Assert.Empty(SessionFork.Create(saved, "fork", saved.Workspace!, DateTimeOffset.UtcNow).Activities);
    }

    [Fact]
    public void Window_UsesActualStartAndSeparatesLogicalRoundsFromProviderReports()
    {
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var start = now.AddDays(-1);
        var request = new ActivitySample("request", start)
        {
            Provider = "provider", Model = "model", Purpose = "Turn", Scope = "Main",
            HttpAttempts = 2, InputTokens = 10, OutputTokens = 4, ReasoningTokens = 0
        };
        var session = new SessionDocument
        {
            CreatedUtc = now.AddDays(-7), UpdatedUtc = now, UserTurns = 10, ModelCalls = 20,
            CumulativeUsage = new SessionUsageDocument { InputTokenCount = 900, OutputTokenCount = 80 },
            Activities =
            [
                request with { Kind = "round", StartedUtc = start.AddTicks(-1) },
                request, request with { InputTokens = null, ReasoningTokens = null },
                request with { Kind = "round" }, new("turn", start), new("tool", now) { Name = "read" },
                request with { Kind = "round", StartedUtc = now.AddTicks(1) }
            ]
        };
        var report = SessionStatsCompiler.Compile([session], now, 1, 5);
        Assert.Equal(1, report.ModelCalls);
        Assert.Equal(1, report.UserTurns);
        Assert.Equal(1, report.ToolCalls);
        Assert.Equal(14, report.TotalTokens);
        Assert.Equal(0, report.ReasoningTokens);
        Assert.Equal("read", Assert.Single(report.TopTools).Name);
        var summary = Assert.Single(report.Activities, row => row.Key.Kind == "request");
        Assert.Equal(2, summary.Count);
        Assert.Equal(4, summary.HttpAttempts);
        Assert.Equal(10, summary.InputTokens);
        Assert.Equal(1, summary.InputReports);
        Assert.Equal(1, summary.ReasoningReports);
        Assert.Equal(0, summary.ReasoningTokens);
    }

    [Fact]
    public void Tracker_SeparatesChildToolResultsAndExcludesContent()
    {
        var ledger = new SessionActivityLedger();
        var tracker = new SessionMetricsTracker(activities: ledger);
        var child = Guid.NewGuid();
        tracker.StartTurn(TimeSpan.Zero, "provider", "model", "work");
        var calls = new ToolCallsIssued([new ToolCall("same", "read", "{}", ToolInputKind.Json)]);
        tracker.Observe(calls, TimeSpan.Zero);
        tracker.Observe(new ChildEventReceived("child", child, calls), TimeSpan.Zero);
        tracker.Reject(child, "same");
        var results = new ToolResultsReceived([new ToolResult("same", "private result", ToolResultStatus.Success)]);
        tracker.Observe(new ChildEventReceived("child", child, results), TimeSpan.FromSeconds(1));
        tracker.Observe(results, TimeSpan.FromSeconds(2));
        tracker.Observe(new CompactionStarted("one", true), TimeSpan.FromSeconds(3));
        tracker.Compacted(TimeSpan.FromSeconds(4), DateTimeOffset.UtcNow, 100, 30);
        tracker.Observe(new CompactionFinished("one", "completed", "private summary"), TimeSpan.FromSeconds(4));
        tracker.FinishTurn("completed", TimeSpan.FromSeconds(5));
        var samples = ledger.Snapshot().Activities;
        Assert.Equal(4, samples.Count);
        Assert.Equal("rejected", samples[0].Outcome);
        Assert.Equal("child", samples[0].ChildId);
        Assert.Equal("succeeded", samples[1].Outcome);
        Assert.Equal(TimeSpan.FromSeconds(2).Ticks, samples[1].DurationTicks);
        Assert.Equal(100, samples[2].BeforeTokens);
        Assert.Equal(30, samples[2].AfterTokens);
        Assert.DoesNotContain("private", System.Text.Json.JsonSerializer.Serialize(samples));
    }
}
