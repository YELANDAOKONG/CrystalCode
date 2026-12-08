using Crystal.Chat;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SideQuestionThreadTests
{
    [Fact]
    public async Task Clear_LateReplyCannotEnterTheNewThread()
    {
        var thread = new SideQuestionThread();
        var snapshots = new List<SideQuestionSnapshot>();
        thread.Changed += (_, snapshot) => snapshots.Add(snapshot);
        var client = new LateStreamingClient();
        var turn = thread.Begin("Old question");
        var running = thread.StreamAsync(turn, client, new ChatRequest([]));
        thread.Track(running);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(5));

        thread.Clear(announce: true);
        thread.Begin("New question");
        var count = snapshots.Count;
        client.Release();
        var response = await running.WaitAsync(TimeSpan.FromSeconds(5));
        thread.Complete(turn, response!);

        Assert.Equal(count, snapshots.Count);
        Assert.Equal("New question", snapshots[^1].PendingQuestion);
        Assert.Empty(snapshots[^1].Exchanges);
        thread.Clear(announce: false);
    }

    [Fact]
    public async Task Clear_SlowLiveDeliveryCannotOverwriteTheEmptyThread()
    {
        var thread = new SideQuestionThread();
        var snapshots = new List<SideQuestionSnapshot>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        thread.Changed += (_, snapshot) =>
        {
            if (snapshot.LiveAnswer.Length > 0)
            {
                entered.TrySetResult();
                release.Task.Wait(TimeSpan.FromSeconds(5));
            }

            lock (snapshots)
            {
                snapshots.Add(snapshot);
            }
        };
        var client = new LateStreamingClient();
        var turn = thread.Begin("Old question");
        var running = thread.StreamAsync(turn, client, new ChatRequest([]));
        thread.Track(running);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(5));
        client.Release();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var clearing = Task.Run(() => thread.Clear(announce: true));
        await Task.Delay(100);
        release.TrySetResult();
        await clearing.WaitAsync(TimeSpan.FromSeconds(5));
        await running.WaitAsync(TimeSpan.FromSeconds(5));

        lock (snapshots)
        {
            Assert.Same(SideQuestionSnapshot.Empty, snapshots[^1]);
        }
    }
}
