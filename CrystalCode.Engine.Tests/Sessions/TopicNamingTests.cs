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
        naming.Start(client, null, new ChatRequest([]), announce: false);
        await client.Started.WaitAsync(TimeSpan.FromSeconds(5));

        naming.Reset("Operator topic", byOperator: true);
        client.Release();
        await naming.Completion.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(("Operator topic", "operator"), naming.Snapshot());
        Assert.False(naming.Running);
        Assert.Empty(completed);
    }
}
