using Crystal;
using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Tools;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultimodalHooksSeeReasoningAndToolsInOrder(bool streaming)
    {
        var reasoning = new MultimodalReasoningItem(new MultimodalReasoningContent([
            new MultimodalReasoningPart(new TextContent("trace"), MultimodalReasoningKind.Trace),
            new MultimodalReasoningPart(new TextContent("summary"), MultimodalReasoningKind.Summary)]));
        var call = new MultimodalToolCall("id", "lookup", "{}", ToolInputKind.Json);
        var result = new MultimodalToolResult("id", [new TextContent("data")], MultimodalToolResultStatus.Success);
        var request = new MultimodalChatRequest([reasoning, call, result,
            new MultimodalMessage(MultimodalChatRole.User, [new TextContent("original")])]);
        var role = new MultimodalChatRole("provider");
        var reply = new MultimodalMessage(role, [new TextContent("first"), new TextContent("second")]);
        var response = new MultimodalChatResponse([new MultimodalChatCandidate([reasoning, reply, call], FinishReason.ToolCalls)]);
        var probe = new Probe();
        var inner = new MixedClient(response);
        using var client = new HookedMultimodalClient(inner, probe.Pipeline, PluginModelPurpose.PluginClient);

        if (streaming)
        {
            Assert.Equal(MultimodalResponseStream.Replay(response), await client.StreamAsync(request).ToArrayAsync());
        }
        else
        {
            Assert.Same(response, await client.CompleteAsync(request));
        }

        probe.Verify(PluginModelPurpose.PluginClient);
        Assert.Equal(2, probe.Requests.Count);
        foreach (var view in probe.Requests)
        {
            Assert.Equal("trace\nsummary", Assert.IsType<PluginModelReasoning>(view.Items[0]).Text);
            Assert.Equal("lookup", Assert.IsType<PluginModelToolCall>(view.Items[1]).Name);
            var tool = Assert.IsType<PluginModelToolResult>(view.Items[2]);
            Assert.Equal(("lookup", "data", true), (tool.Name, tool.Text, tool.Success));
        }
        Assert.Same(reasoning, inner.Request!.Items[0]);
        Assert.Same(call, inner.Request.Items[1]);
        Assert.Same(result, inner.Request.Items[2]);
        var message = Assert.IsType<MultimodalMessage>(inner.Request.Items[3]);
        Assert.Equal("ordinary", Assert.IsType<TextContent>(message.Contents[0]).Text);
        Assert.Collection(probe.Response!.Items,
            item => Assert.Equal("trace\nsummary", Assert.IsType<PluginModelReasoning>(item).Text),
            item => Assert.Equal("first",
                Assert.IsType<PluginModelMessage>(item).Text),
            item =>
            {
                var block = Assert.IsType<PluginModelMessage>(item);
                Assert.Equal((role.Value, "second"), (block.Role.Value, block.Text));
            },
            item => Assert.Equal("lookup", Assert.IsType<PluginModelToolCall>(item).Name));
    }

    private sealed class MixedClient(MultimodalChatResponse response) : IStreamingMultimodalChatClient
    {
        public MultimodalChatCapabilities Capabilities => new ChildVisionClient().Capabilities;
        public MultimodalChatRequest? Request { get; private set; }

        public Task<MultimodalChatResponse> CompleteAsync(MultimodalChatRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(response);
        }

        public IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
            MultimodalChatRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            return MultimodalResponseStream.Replay(response).ToAsyncEnumerable();
        }
    }

    private sealed class Probe : IPluginHook, IPluginRawHook
    {
        private readonly List<(PluginModelPurpose Purpose, string Text)> _calls = [];
        public List<PluginModelRequest> Requests { get; } = [];
        public PluginModelResponse? Response { get; private set; }
        public PluginHookPipeline Pipeline => new([this], rawHooks: [this]);

        public ValueTask<IReadOnlyList<PluginModelItem>?> RebuildModelAsync(
            PluginModelRequest request, CancellationToken cancellationToken = default) => Rewrite(request, "raw");

        public ValueTask<IReadOnlyList<PluginModelItem>?> TransformModelAsync(
            PluginModelRequest request, CancellationToken cancellationToken = default) => Rewrite(request, "ordinary");

        private ValueTask<IReadOnlyList<PluginModelItem>?> Rewrite(PluginModelRequest request, string text)
        {
            Requests.Add(request);
            var message = request.Items.OfType<PluginModelMessage>().Single();
            _calls.Add((request.Purpose, message.Text));
            return ValueTask.FromResult<IReadOnlyList<PluginModelItem>?>(request.Items.Select(item =>
                item == message ? new PluginModelMessage(message.Id, message.Role, text) : item).ToArray());
        }

        public ValueTask OnModelResponseAsync(PluginModelResponse response, CancellationToken cancellationToken = default)
        {
            Response = response;
            _calls.Add((response.Purpose, "response"));
            return ValueTask.CompletedTask;
        }

        public void Verify(PluginModelPurpose purpose) =>
            Assert.Equal([(purpose, "original"), (purpose, "raw"), (purpose, "response")], _calls);
    }
}
