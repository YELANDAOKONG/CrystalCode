using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Tools;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Interfaces;
using CrystalCode.Plugins.Clients;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class MultimodalStreamingTurnTests
{
    [Fact]
    public async Task RunAsync_ReplaysToolImageIntoNextModelRound()
    {
        var client = new ScriptedClient();
        var images = new Dictionary<int, ImageAttachment>();
        var observer = new CountObserver();
        var turn = new MultimodalStreamingTurn(
            client,
            new ImageToolExecutor(),
            TurnLimits.Unlimited,
            images,
            observer);

        var result = await turn.RunAsync(
            [new ChatMessage(ChatRole.User, "render")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal([(1, 0), (1, 1), (2, 1)], observer.Counts);
        Assert.Equal((result.ModelCallCount, result.ToolCallCount), observer.Counts[^1]);
        Assert.Equal(["start", "issued", "result", "completed", "start", "completed"], observer.Rounds);
        Assert.Equal([4L], observer.ReportedReasoning);
        Assert.Null(result.AccumulatedUsage);
        var toolResult = Assert.Single(result.Transcript.OfType<ToolResult>());
        var reference = Assert.Single(SessionContent.FromToolResult(toolResult).Parts.OfType<SessionAttachmentPart>());
        Assert.Equal(1, reference.Number);
        Assert.Equal("rendered\n\n", toolResult.Text);
        Assert.Single(images);
        Assert.Equal(2, client.Requests.Count);
        var replay = Assert.IsType<MultimodalToolResult>(
            client.Requests[1].Items.OfType<MultimodalToolResult>().Single());
        Assert.Contains(replay.Contents, content => content is ImageContent);
    }

    [Fact]
    public async Task RunAsync_ClipboardReservationDuringToolImageInsertion_UsesDistinctNumber()
    {
        var client = new ScriptedClient();
        var images = new Dictionary<int, ImageAttachment>();
        var imageGate = new object();
        var nextNumber = 1;
        var clipboardNumber = 0;
        int ReserveNumber()
        {
            lock (imageGate)
            {
                return nextNumber++;
            }
        }

        void AddImage(ImageAttachment image)
        {
            lock (imageGate)
            {
                if (clipboardNumber == 0)
                {
                    clipboardNumber = ReserveNumber();
                    images.Add(clipboardNumber, new ImageAttachment(
                        clipboardNumber,
                        "image/png",
                        new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }));
                }

                images.Add(image.Number, image);
            }
        }

        Dictionary<int, ImageAttachment> Snapshot()
        {
            lock (imageGate)
            {
                return new Dictionary<int, ImageAttachment>(images);
            }
        }

        var turn = new MultimodalStreamingTurn(
            client,
            new ImageToolExecutor(),
            TurnLimits.Unlimited,
            Snapshot(),
            null,
            null,
            null,
            null,
            ReserveNumber,
            AddImage,
            Snapshot);

        var result = await turn.RunAsync(
            [new ChatMessage(ChatRole.User, "render")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(2, clipboardNumber);
        Assert.Equal([1, 2], images.Keys.Order());
    }

    [Fact]
    public async Task RunAsync_ZeroToolBudgetKeepsTextAndDropsTheCall()
    {
        var observer = new CountObserver();
        var turn = new MultimodalStreamingTurn(
            new BudgetClient(),
            new ImageToolExecutor(),
            new TurnLimits(2, 0, TimeSpan.FromSeconds(5)),
            new Dictionary<int, ImageAttachment>(),
            observer);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "render")]);

        Assert.Equal(TurnStopReason.ToolCallLimitReached, result.StopReason);
        Assert.Equal([(1, 0)], observer.Counts);
        Assert.Equal(["start", "tool_call_limit_reached"], observer.Rounds);
        Assert.Equal(0, result.ToolCallCount);
        Assert.DoesNotContain(result.Transcript, static item => item is ToolCall or ToolResult);
        Assert.Equal("partial", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    [Fact]
    public async Task RunAsync_PausedRoundResumesWithItsTextAsTheLastAssistantTurn()
    {
        var client = new PausingClient();
        var turn = new MultimodalStreamingTurn(
            client,
            new ImageToolExecutor(),
            TurnLimits.Unlimited,
            new Dictionary<int, ImageAttachment>());

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "look it up")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(2, client.Requests.Count);
        var resumed = Assert.IsType<MultimodalMessage>(client.Requests[1].Items[^1]);
        Assert.Equal(MultimodalChatRole.Assistant, resumed.Role);
        Assert.Equal("done", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    private sealed class CountObserver : ITurnObserver
    {
        public List<(int ModelCalls, int ToolCalls)> Counts { get; } = [];

        public List<long> ReportedReasoning { get; } = [];

        public void OnReasoningUsed(long tokens) => ReportedReasoning.Add(tokens);

        public void OnCallCountsUpdated(int modelCalls, int toolCalls) => Counts.Add((modelCalls, toolCalls));
        public void OnStreamEvent(ChatStreamEvent streamEvent) { }
        public void OnRetry(SessionRetryAttempt attempt) { }
        public void OnModelRoundClosed() { }
        public List<string> Rounds { get; } = [];
        public void OnModelRoundStarted() => Rounds.Add("start");
        public void OnModelRoundFinished(string reason, TokenUsage? usage) => Rounds.Add(reason);
        public void OnToolCalls(IReadOnlyList<ToolCall> calls)
        {
            Assert.Equal((1, 1), Counts[^1]);
            Rounds.Add("issued");
        }

        public void OnToolResults(IReadOnlyList<ToolResult> results) => Rounds.Add("result");
        public void OnUsageUpdated(TokenUsage? contextUsage, TokenUsage? turnCumulativeUsage = null) { }
        public void OnFault(string message) { }
    }

    private sealed class PausingClient : IStreamingMultimodalChatClient
    {
        public MultimodalChatCapabilities Capabilities { get; } = new(
            [new MultimodalContentCapability(ContentModality.Text)],
            [new MultimodalContentCapability(ContentModality.Text)],
            supportsTools: true);

        public List<MultimodalChatRequest> Requests { get; } = [];

        public Task<MultimodalChatResponse> CompleteAsync(
            MultimodalChatRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
            MultimodalChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            var paused = Requests.Count == 1;
            yield return new MultimodalMessageStarted(0, 0, MultimodalChatRole.Assistant);
            yield return new MultimodalMessageTextDelta(0, 0, 0, paused ? "searching" : "done");
            yield return new MultimodalChatCandidateCompleted(
                0,
                paused ? ProviderFinishReason.PauseTurn : FinishReason.Stop);
        }
    }

    private sealed class BudgetClient : IStreamingMultimodalChatClient
    {
        public MultimodalChatCapabilities Capabilities { get; } = new(
            [new MultimodalContentCapability(ContentModality.Text)],
            [new MultimodalContentCapability(ContentModality.Text)],
            supportsTools: true);

        public Task<MultimodalChatResponse> CompleteAsync(
            MultimodalChatRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
            MultimodalChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new MultimodalMessageStarted(0, 0, MultimodalChatRole.Assistant);
            yield return new MultimodalMessageTextDelta(0, 0, 0, "partial");
            yield return JsonMultimodalToolCallDelta(0, 1, "call_1", "render", "{}");
            yield return new MultimodalChatCandidateCompleted(0, FinishReason.ToolCalls);
        }
    }

    private sealed class ScriptedClient : IStreamingMultimodalChatClient
    {
        public MultimodalChatCapabilities Capabilities { get; } = new(
            [
                new MultimodalContentCapability(ContentModality.Text),
                new MultimodalContentCapability(
                    ContentModality.Image,
                    [MediaSourceKind.Inline, MediaSourceKind.Uri])
            ],
            [new MultimodalContentCapability(ContentModality.Text)],
            supportsTools: true);

        public List<MultimodalChatRequest> Requests { get; } = [];

        public Task<MultimodalChatResponse> CompleteAsync(
            MultimodalChatRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
            MultimodalChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            if (Requests.Count == 1)
            {
                yield return JsonMultimodalToolCallDelta(
                    0,
                    0,
                    "call_1",
                    "render",
                    "{}");
                yield return new MultimodalChatUsageReceived(new TokenUsage(20, 5, 4));
                yield return new MultimodalChatCandidateCompleted(
                    0,
                    FinishReason.ToolCalls);
                yield break;
            }

            yield return new MultimodalMessageStarted(
                0,
                0,
                MultimodalChatRole.Assistant);
            yield return new MultimodalMessageTextDelta(0, 0, 0, "done");
            yield return new MultimodalChatCandidateCompleted(0, FinishReason.Stop);
        }
    }

    private sealed class ImageToolExecutor : IMultimodalToolExecutor
    {
        public IReadOnlyList<ToolDefinition> Definitions { get; } =
        [
            ToolDefinition.Json(
                "render",
                JsonDocument.Parse("{\"type\":\"object\"}").RootElement,
                "Render an image")
        ];

        public Task<IReadOnlyList<MultimodalToolResult>> ExecuteAsync(
            IEnumerable<MultimodalToolCall> calls,
            CancellationToken cancellationToken = default)
        {
            var call = Assert.Single(calls);
            IReadOnlyList<MultimodalToolResult> results =
            [
                new MultimodalToolResult(
                    call.CallId,
                    [
                        new TextContent("rendered"),
                        new ImageContent(new ImageMedia(
                            new InlineMediaSource(
                                new byte[]
                                {
                                    0x89, 0x50, 0x4e, 0x47,
                                    0x0d, 0x0a, 0x1a, 0x0a
                                }),
                            new MediaMimeType("image/png")))
                    ])
            ];
            return Task.FromResult(results);
        }
    }
}
