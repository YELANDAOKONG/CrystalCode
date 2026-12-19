using Crystal;
using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Plugins.Disk;
using CrystalCode.Engine.Tests.Sessions;
using CrystalCode.Engine.Tests.Tools.Resources;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Hooks.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Plugins;

public sealed class AuxiliaryModelHookTests
{
    [Theory]
    [InlineData(PluginModelPurpose.Review)]
    [InlineData(PluginModelPurpose.ExtendedReview)]
    [InlineData(PluginModelPurpose.PursueCompaction)]
    [InlineData(PluginModelPurpose.Compaction)]
    [InlineData(PluginModelPurpose.PluginClient)]
    public async Task CompletionRunsRawThenOrdinaryThenResponse(PluginModelPurpose purpose)
    {
        var probe = new Probe();
        var inner = new GatedReviewStreamingClient();
        inner.Release("verdict");
        using var client = new HookedChatClient(inner, probe.Pipeline, purpose);
        var request = new ChatRequest([new ChatMessage(ChatRole.User, "original")]);

        await client.CompleteAsync(request);

        probe.Verify(purpose);
        Assert.Equal("original", Assert.IsType<ChatMessage>(Assert.Single(request.Items)).Text);
    }

    [Theory]
    [InlineData(PluginModelPurpose.TopicNaming)]
    [InlineData(PluginModelPurpose.Pursue)]
    [InlineData(PluginModelPurpose.PluginClient)]
    public async Task StreamingForwardsEventsAndReportsOnce(PluginModelPurpose purpose)
    {
        var probe = new Probe();
        ChatStreamEvent[] events = [new ChatTextDelta(0, 0, ChatRole.Assistant, "reply"),
            new ChatCandidateCompleted(0, FinishReason.Stop)];
        var inner = new ScriptedStreamingClient(events);
        using var client = new HookedChatClient(inner, probe.Pipeline, purpose);
        var request = new ChatRequest([new ChatMessage(ChatRole.User, "original")]);

        Assert.Equal(events, await client.StreamAsync(request).ToArrayAsync());

        probe.Verify(purpose);
        Assert.Equal("ordinary", Assert.IsType<ChatMessage>(Assert.Single(inner.LastRequest!.Items)).Text);
    }

    [Fact]
    public async Task ResourceHooksKeepAttachmentAndRewriteText()
    {
        var probe = new Probe();
        var inner = new DescribeResourceToolTests.ScriptedDescriptionClient("answer");
        using var client = new HookedMultimodalClient(inner, probe.Pipeline, PluginModelPurpose.ResourceDescription);
        var image = new ImageContent(new ImageMedia(
            new InlineMediaSource(new byte[] { 1, 2, 3 }), new MediaMimeType("image/png")));
        var request = new MultimodalChatRequest(
            [new MultimodalMessage(MultimodalChatRole.User, [new TextContent("original"), image])]);

        await client.CompleteAsync(request);

        probe.Verify(PluginModelPurpose.ResourceDescription);
        var message = Assert.IsType<MultimodalMessage>(Assert.Single(inner.Request!.Items));
        Assert.Equal("ordinary", Assert.IsType<TextContent>(message.Contents[0]).Text);
        Assert.Same(image, message.Contents[1]);
    }

    [Fact]
    public async Task MultimodalStreamRewritesOnlyText()
    {
        var probe = new Probe();
        var inner = new ChildVisionClient();
        using var client = new HookedMultimodalClient(inner, probe.Pipeline, PluginModelPurpose.PluginClient);
        var request = new MultimodalChatRequest([new MultimodalMessage(MultimodalChatRole.User, [new TextContent("original")])]);

        await client.StreamAsync(request).ToArrayAsync();

        probe.Verify(PluginModelPurpose.PluginClient);
        var message = Assert.IsType<MultimodalMessage>(Assert.Single(Assert.Single(inner.Requests).Items));
        Assert.Equal("ordinary", Assert.IsType<TextContent>(Assert.Single(message.Contents)).Text);
    }

    private sealed class Probe : IPluginHook, IPluginRawHook
    {
        private readonly List<(PluginModelPurpose Purpose, string Text)> _calls = [];
        public PluginHookPipeline Pipeline => new([this], rawHooks: [this]);

        public ValueTask<IReadOnlyList<PluginModelItem>?> RebuildModelAsync(
            PluginModelRequest request, CancellationToken cancellationToken = default) => Rewrite(request, "raw");

        public ValueTask<IReadOnlyList<PluginModelItem>?> TransformModelAsync(
            PluginModelRequest request, CancellationToken cancellationToken = default) => Rewrite(request, "ordinary");

        private ValueTask<IReadOnlyList<PluginModelItem>?> Rewrite(PluginModelRequest request, string text)
        {
            var message = (PluginModelMessage)request.Items.Single();
            _calls.Add((request.Purpose, message.Text));
            return ValueTask.FromResult<IReadOnlyList<PluginModelItem>?>([new PluginModelMessage(message.Id, message.Role, text)]);
        }

        public ValueTask OnModelResponseAsync(PluginModelResponse response, CancellationToken cancellationToken = default)
        {
            _calls.Add((response.Purpose, "response"));
            return ValueTask.CompletedTask;
        }

        public void Verify(PluginModelPurpose purpose) =>
            Assert.Equal([(purpose, "original"), (purpose, "raw"), (purpose, "response")], _calls);
    }
}
