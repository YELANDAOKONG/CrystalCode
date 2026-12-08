using Crystal.Chat;

using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class TopicNamingTests
{
    [Fact]
    public async Task Reset_LateReplyKeepsTheOperatorTopicAndPublishesNoCompletion()
    {
        var naming = new TopicNaming();
        var client = new LateStreamingClient();
        var completed = new List<TopicNamingResult>();
        naming.Completed += (_, result) => completed.Add(result);
        naming.Start(() => (client, null), new ChatRequest([]), announce: false);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(5));

        naming.Reset("Operator topic", byOperator: true);
        client.Release();
        await naming.Completion.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(("Operator topic", "operator"), naming.Snapshot());
        Assert.False(naming.Running);
        Assert.Empty(completed);
    }

    [Fact]
    public async Task Start_ClientSetupFailureIsReportedWithoutThrowingOrBlocking()
    {
        var naming = new TopicNaming();
        var completed = new List<TopicNamingResult>();
        naming.Completed += (_, result) => completed.Add(result);
        var gate = new ManualResetEventSlim();

        naming.Start(
            () =>
            {
                gate.Wait(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("No credentials.");
            },
            new ChatRequest([]),
            announce: false);

        Assert.True(naming.Running);
        gate.Set();
        await naming.Completion.WaitAsync(TimeSpan.FromSeconds(5));

        var result = Assert.Single(completed);
        Assert.Null(result.Topic);
        Assert.Contains("No credentials.", result.Error);
        Assert.False(naming.Running);
    }
}
