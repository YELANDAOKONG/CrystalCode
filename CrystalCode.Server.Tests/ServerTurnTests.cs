using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Server.Endpoints;
using CrystalCode.Server.Events;
using CrystalCode.Server.Wire;

using Xunit;

namespace CrystalCode.Server.Tests;

public sealed class ServerTurnTests
{
    [Fact]
    public void Statistics_KeepChromeAndMatchSnapshotAcrossChangesAndReset()
    {
        var hub = new EventHub(100, 1000000);
        var chrome = new SessionChrome("model", "/workspace", false, ApprovalMode.Default, "", "", 100, SessionId: "old")
        {
            Metrics = new SessionMetrics { RequestTicks = TimeSpan.TicksPerSecond, OutputTokens = 20, Succeeded = 3, Rejected = 1 }
        };
        hub.OnEvent(new SessionStarted(chrome));
        hub.OnEvent(new UsageChanged(new TokenUsage(40, 10), new TokenUsage(120, 30), 100, false));
        var cache = new SessionCacheUsage { ReadTokens = 10, ComparableInputTokens = 40, ComparableReadTokens = 10 };
        using var cursor = hub.Subscribe(hub.LastSequence, "observer")!;
        hub.OnEvent(new CacheUsageChanged(new SessionCacheUsage { RequestCount = 4 }) { LastMainRequest = cache });
        Assert.True(cursor.Reader.TryRead(out _));
        Assert.True(cursor.Reader.TryRead(out var change));
        using var message = JsonDocument.Parse(change.Json);
        Assert.Equal("session.stats.changed", message.RootElement.GetProperty("type").GetString());
        var stats = message.RootElement.GetProperty("data").GetProperty("sessionStats");
        Assert.Equal(Snapshot(hub).GetProperty("sessionStats").GetRawText(), stats.GetRawText());
        Assert.Equal(50, stats.GetProperty("context").GetProperty("remainingTokens").GetInt32());
        Assert.Equal(25, stats.GetProperty("lastRequest").GetProperty("cache").GetProperty("hitRatePercent").GetInt32());
        Assert.Equal(4, stats.GetProperty("cumulative").GetProperty("cache").GetProperty("requestCount").GetInt32());
        Assert.Equal(75, stats.GetProperty("tools").GetProperty("successRatePercent").GetInt32());
        Assert.Equal(20, stats.GetProperty("performance").GetProperty("outputTokensPerSecond").GetInt32());
        hub.OnEvent(new ContextEstimated(120));
        Assert.Equal(0, Snapshot(hub).GetProperty("sessionStats").GetProperty("context").GetProperty("remainingTokens").GetInt32());
        hub.OnEvent(new ChromeChanged(chrome with { SessionId = "new", Metrics = new() }));
        var reset = Snapshot(hub).GetProperty("sessionStats");
        Assert.Equal("new", reset.GetProperty("sessionId").GetString());
        Assert.Equal(JsonValueKind.Null, reset.GetProperty("lastRequest").GetProperty("cache").ValueKind);
        Assert.Equal(JsonValueKind.Null, reset.GetProperty("context").GetProperty("usedTokens").ValueKind);
        Assert.Equal(JsonValueKind.Null, reset.GetProperty("tools").GetProperty("successRatePercent").ValueKind);
    }

    [Fact]
    public void Statistics_CoalesceInterimUsageButFlushFinalTotals()
    {
        var clock = new Clock();
        var hub = new EventHub(100, 1000000, clock);
        hub.OnEvent(new SessionStarted(new SessionChrome("model", "/workspace", false, ApprovalMode.Default, "", "", 100)));
        using var cursor = hub.Subscribe(hub.LastSequence, "observer")!;
        hub.OnEvent(new UsageChanged(null, new TokenUsage(10, 1), 100, true));
        clock.Advance(10);
        hub.OnEvent(new UsageChanged(null, new TokenUsage(10, 2), 100, true));
        hub.OnEvent(new UsageChanged(null, new TokenUsage(10, 2), 100, false));
        var totals = new List<int>();
        while (cursor.Reader.TryRead(out var item))
        {
            using var message = JsonDocument.Parse(item.Json);
            if (message.RootElement.GetProperty("type").GetString() == "session.stats.changed")
            {
                totals.Add(message.RootElement.GetProperty("data").GetProperty("sessionStats")
                    .GetProperty("cumulative").GetProperty("outputTokens").GetInt32());
            }
        }
        Assert.Equal([1, 2], totals);
    }

    [Fact]
    public void Snapshot_PreservesParentTimingAndToolsPastEventEviction()
    {
        var clock = new Clock();
        var hub = new EventHub(1, 8192, clock);
        hub.OnEvent(new TurnStarted());
        hub.OnEvent(new StreamReceived(new ChatTextDelta(0, 0, ChatRole.Assistant, "working")));
        clock.Advance(1200);
        var batch = new ToolResultsReceived([new ToolResult("call", "done", ToolResultStatus.Success)]);
        hub.OnEvent(batch);
        hub.OnEvent(new ChildEventReceived("child", Guid.NewGuid(), batch));
        clock.Advance(300);

        var active = Snapshot(hub);
        Assert.Equal(1500, active.GetProperty("turnElapsedMilliseconds").GetInt64());
        Assert.Equal(1, active.GetProperty("turnToolCalls").GetInt32());
        Assert.Equal(300, active.GetProperty("progress").GetProperty("elapsedMilliseconds").GetInt64());

        using var subscription = hub.Subscribe(active.GetProperty("lastSeq").GetInt64(), "observer");
        Assert.NotNull(subscription);
        clock.Advance(200);
        hub.OnEvent(new TurnFinished(new TurnResult(TurnStopReason.Completed, 2, 1, null, []), null, null, 8000));
        Assert.True(subscription.Reader.TryRead(out var item));
        using var message = JsonDocument.Parse(item.Json);
        Assert.Equal(1700, message.RootElement.GetProperty("data").GetProperty("elapsedMilliseconds").GetInt64());
        clock.Advance(400);
        var finished = Snapshot(hub);
        Assert.False(finished.TryGetProperty("turnElapsedMilliseconds", out _));
        Assert.False(finished.TryGetProperty("turnToolCalls", out _));
        Assert.Equal(1700, finished.GetProperty("lastTurn").GetProperty("elapsedMilliseconds").GetInt64());

        hub.OnEvent(new TurnStarted());
        Assert.Equal(0, Snapshot(hub).GetProperty("turnToolCalls").GetInt32());
        hub.OnEvent(new ErrorWritten("failed") { TurnFailure = true });
        Assert.False(Snapshot(hub).TryGetProperty("turnToolCalls", out _));
        hub.OnEvent(new HistoryReplayed([]));
        Assert.Equal(JsonValueKind.Null, Snapshot(hub).GetProperty("lastTurn").ValueKind);
    }

    private static JsonElement Snapshot(EventHub hub)
    {
        using var document = JsonDocument.Parse(Json.Write(writer => hub.WriteSnapshot(writer,
            (output, snapshot) => SnapshotWriter.Write(output, snapshot, "ready", [], "observer"))));
        return document.RootElement.Clone();
    }

    private sealed class Clock : TimeProvider
    {
        private long _milliseconds;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _milliseconds;
        public void Advance(long milliseconds) => _milliseconds += milliseconds;
    }
}
