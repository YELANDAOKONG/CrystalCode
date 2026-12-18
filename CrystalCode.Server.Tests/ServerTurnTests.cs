using System.Text.Json;

using Crystal.Chat;
using Crystal.Tools;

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
