using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Children;
using CrystalCode.Engine.Tools.Todos;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionEventsTests
{
    [Fact]
    public async Task ParallelChildrenKeepToolEventsAndOriginsSeparate()
    {
        var recorded = new RecordingSessionObserver();
        var events = new SessionEvents(recorded, new SessionRecall());
        var usage = new SessionUsage(events);
        var store = new ChildSessionStore();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task RunAsync(string id, bool first)
        {
            using var scope = events.BeginOrigin(id);
            var document = new ChildSessionDocument { Id = id };
            events.EnterChild(new ChildTurnObserver(document, Guid.NewGuid(), true, new TodoList(), store, events, usage));
            if (first)
            {
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            else
            {
                ready.SetResult();
            }

            events.PublishToolEvent(new NoteWritten(id));
        }

        await Task.WhenAll(RunAsync("first", true), RunAsync("second", false));
        Assert.Null(events.Child);
        Assert.Null(events.CurrentOrigin);
        Assert.Equal(2, recorded.Events.Count);
        foreach (var item in recorded.Events)
        {
            var received = Assert.IsType<ChildEventReceived>(item);
            Assert.Equal(received.ChildSessionId, received.Origin);
            Assert.Equal(received.ChildSessionId, Assert.IsType<NoteWritten>(received.Event).Text);
        }

        events.PublishToolEvent(new NoteWritten("parent"));
        Assert.IsType<NoteWritten>(recorded.Events[^1]);
    }
}
