using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Plugins.Disk;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tests.Sessions;
using CrystalCode.Engine.Tests.Tools;
using CrystalCode.Engine.Tools;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Hooks.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Plugins;

public sealed class InferenceHookTests
{
    private static PluginHttpHooks Inference(PluginHookPipeline pipeline, PluginHttpPurpose purpose = PluginHttpPurpose.Turn) =>
        new(() => pipeline, () => new PluginHttpContext("provider", "model", "protocol", purpose, "session", null));

    [Fact]
    public async Task ReviewConsumesRewrittenVerdictAndCorrelatesWithHttp()
    {
        using var root = new TemporaryWorkspace();
        var hook = new VerdictHook();
        var pipeline = new PluginHookPipeline([], rawHooks: [hook]);
        Assert.True(pipeline.HasInferenceHooks);
        var inference = Inference(pipeline, PluginHttpPurpose.Review);
        var provider = new ReviewProvider(inference);
        using var client = new InferenceChatClient(provider, inference);
        var reviewer = new ModelApprovalReviewer(client);
        var call = new ToolCall("c", "write", """{"path":"file","contents":"x"}""", ToolInputKind.Json);
        var classification = new ToolClassifier(new Workspace(root.Path)).Classify(call);

        var verdict = await reviewer.ReviewAsync(new ApprovalReviewRequest(call, classification, "Write file."));

        Assert.True(verdict.IsAllow);
        Assert.Equal(PluginModelPurpose.Review, hook.Request?.ModelPurpose);
        Assert.NotEqual(Guid.Empty, hook.Request!.InferenceId);
        Assert.Equal(hook.Request.InferenceId, provider.Http?.InferenceId);
        Assert.Equal(hook.Request.InferenceId, hook.Response?.InferenceId);
        Assert.Equal("echo", Assert.Single(provider.Request!.Tools).Name);
        Assert.NotNull(provider.Request.JsonOutput);
        Assert.NotNull(provider.Request.Reasoning);
        Assert.Equal(2, hook.Candidates);
    }

    [Fact]
    public async Task StreamEventsCanBeDroppedAndExpandedWithoutBuffering()
    {
        var pipeline = new PluginHookPipeline([], rawHooks: [new EventHook()]);
        Assert.True(pipeline.HasInferenceHooks);
        Assert.False(pipeline.BufferText);
        var provider = new ScriptedStreamingClient(
            [new ChatTextDelta(0, 0, ChatRole.Assistant, "drop"),
             new ChatTextDelta(0, 0, ChatRole.Assistant, "expand"),
             new ChatCandidateCompleted(0, FinishReason.Stop)]);
        using var client = new InferenceChatClient(provider, Inference(pipeline));

        var events = await client.StreamAsync(new ChatRequest([])).ToArrayAsync();

        Assert.Equal(["first", "second"], events.OfType<ChatTextDelta>().Select(delta => delta.Text));
        Assert.IsType<ChatCandidateCompleted>(events[^1]);
    }

    [Fact]
    public async Task RewrittenToolStillRequiresPolicyAndFinalTextMatchesReplay()
    {
        var hook = new TurnHook();
        var pipeline = new PluginHookPipeline([hook], rawHooks: [hook]);
        Assert.True(pipeline.BufferText);
        var provider = new ScriptedStreamingClient(Round(), Round());
        using var client = new InferenceChatClient(provider, Inference(pipeline));
        var calls = new List<string>();
        var executor = new ToolExecutor(new ToolCatalog([new EchoTool()]),
            new ToolExecutionOptions(ToolExecutionMode.Serial, 1), (call, _) =>
            {
                calls.Add(call.Name);
                return ValueTask.FromResult(ToolInvocationDecision.Reject(new ToolOutput("denied", ToolResultStatus.Failure)));
            });
        var turn = new StreamingTurn(client, executor, new TurnLimits(4, 4, TimeSpan.FromSeconds(5)));

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "test")]);

        Assert.Equal(["echo"], calls);
        Assert.Equal("denied", Assert.Single(result.Transcript.OfType<ToolResult>()).Text);
        Assert.Equal("raw ordinary", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
        Assert.Equal(2, hook.Ids.Distinct().Count());

        static ChatStreamEvent[] Round() =>
            [new ChatTextDelta(0, 0, ChatRole.Assistant, "original"), new ChatCandidateCompleted(0, FinishReason.Stop)];
    }

    [Fact]
    public async Task MultimodalRewritesReplaceStreamBeforeDelivery()
    {
        var hook = new MediaHook();
        var pipeline = new PluginHookPipeline([], rawHooks: [hook]);
        var inner = new ChildVisionClient();
        using var client = new InferenceMultimodalClient(inner, Inference(pipeline));
        var request = new MultimodalChatRequest([new MultimodalMessage(MultimodalChatRole.User, [new TextContent("original")])]);

        var events = await client.StreamAsync(request).ToArrayAsync();

        Assert.Empty(Assert.Single(inner.Requests).Tools);
        Assert.Equal("changed", Assert.IsType<TextContent>(Assert.IsType<MultimodalMessage>(
            Assert.Single(inner.Requests[0].Items)).Contents[0]).Text);
        Assert.True(hook.Events > 0);
        Assert.DoesNotContain(events, item => item is MultimodalToolCallDelta);
        Assert.Equal("replacement", Assert.IsType<TextContent>(
            Assert.Single(events.OfType<MultimodalMessageContentReceived>()).Content).Text);
        Assert.Equal(7, Assert.Single(events.OfType<MultimodalChatUsageReceived>()).Usage.TotalTokenCount);
    }

    private sealed class ReviewProvider(PluginHttpHooks inference) : IStreamingChatClient
    {
        public ChatRequest? Request { get; private set; }
        public PluginHttpContext? Http { get; private set; }

        public async Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            using var send = new HttpRequestMessage();
            Http = inference.Begin(send)?.Context;
            Request = request;
            var candidate = new ChatCandidate([new ChatMessage(ChatRole.Assistant, "invalid")], FinishReason.Stop);
            return new ChatResponse([candidate, candidate]);
        }

        public IAsyncEnumerable<ChatStreamEvent> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class VerdictHook : IPluginRawHook
    {
        public PluginHttpContext? Request { get; private set; }
        public PluginHttpContext? Response { get; private set; }
        public int Candidates { get; private set; }

        public ValueTask<ChatRequest?> RewriteModelRequestAsync(ChatRequest value, PluginHttpContext context, CancellationToken token)
        {
            Request = context;
            return ValueTask.FromResult<ChatRequest?>(new ChatRequest(value.Items, [new EchoTool().Definition],
                new ReasoningOptions(ReasoningMode.Enabled, ReasoningEffort.Low),
                new JsonOutputRequirement(JsonSerializer.SerializeToElement(true))));
        }

        public ValueTask<ChatResponse?> RewriteModelResponseAsync(ChatResponse value, PluginHttpContext context, CancellationToken token)
        {
            Response = context;
            Candidates = value.Candidates.Count;
            const string json = """{"outcome":"allow","risk_level":"low","user_authorization":"high","rationale":"Requested."}""";
            return ValueTask.FromResult<ChatResponse?>(new ChatResponse(
                [new ChatCandidate([new ChatMessage(ChatRole.Assistant, json)], FinishReason.Stop)]));
        }
    }

    private sealed class EventHook : IPluginRawHook
    {
        public ValueTask<IReadOnlyList<ChatStreamEvent>?> RewriteModelStreamEventAsync(
            ChatStreamEvent value, PluginHttpContext context, CancellationToken token) =>
            ValueTask.FromResult<IReadOnlyList<ChatStreamEvent>?>(value switch
            {
                ChatTextDelta { Text: "drop" } => [],
                ChatTextDelta => [new ChatTextDelta(0, 0, ChatRole.Assistant, "first"),
                    new ChatTextDelta(0, 0, ChatRole.Assistant, "second")],
                _ => null
            });
    }

    private sealed class TurnHook : IPluginHook, IPluginRawHook
    {
        public List<Guid> Ids { get; } = [];

        public ValueTask<ChatResponse?> RewriteModelResponseAsync(ChatResponse value, PluginHttpContext context, CancellationToken token)
        {
            Ids.Add(context.InferenceId);
            var candidate = Ids.Count == 1
                ? new ChatCandidate([new ToolCall("id", "echo", "{}", ToolInputKind.Json)], FinishReason.ToolCalls)
                : new ChatCandidate([new ChatMessage(ChatRole.Assistant, "raw")], FinishReason.Stop);
            return ValueTask.FromResult<ChatResponse?>(new ChatResponse([candidate]));
        }

        public ValueTask<string?> TransformModelResponseAsync(string text, PluginHttpContext context, CancellationToken token) =>
            ValueTask.FromResult<string?>(text + " ordinary");
    }

    private sealed class MediaHook : IPluginRawHook
    {
        public int Events { get; private set; }

        public ValueTask<MultimodalChatRequest?> RewriteMultimodalModelRequestAsync(
            MultimodalChatRequest value, PluginHttpContext context, CancellationToken token) =>
            ValueTask.FromResult<MultimodalChatRequest?>(new MultimodalChatRequest(
                [new MultimodalMessage(MultimodalChatRole.User, [new TextContent("changed")])]));

        public ValueTask<IReadOnlyList<MultimodalChatStreamEvent>?> RewriteMultimodalModelStreamEventAsync(
            MultimodalChatStreamEvent value, PluginHttpContext context, CancellationToken token)
        {
            Events++;
            return ValueTask.FromResult<IReadOnlyList<MultimodalChatStreamEvent>?>(null);
        }

        public ValueTask<MultimodalChatResponse?> RewriteMultimodalModelResponseAsync(
            MultimodalChatResponse value, PluginHttpContext context, CancellationToken token) =>
            ValueTask.FromResult<MultimodalChatResponse?>(new MultimodalChatResponse(
                [new MultimodalChatCandidate([new MultimodalMessage(MultimodalChatRole.Assistant,
                    [new TextContent("replacement")])], FinishReason.Stop)], new TokenUsage(3, 4)));
    }
}
