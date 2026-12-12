using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Interfaces;
using CrystalCode.Engine.Tools;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.DeepSeek;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class StreamingTurnTests
{
    [Fact]
    public async Task RunAsync_CompletesWhenModelReturnsText()
    {
        var client = new ScriptedStreamingClient(TextRound("done"));
        var turn = CreateTurn(client);

        var result = await turn.RunAsync(
            [new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(1, result.ModelCallCount);
        Assert.Equal(0, result.ToolCallCount);
        Assert.Equal("done", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    [Fact]
    public async Task RunAsync_ReportsEachResponseBeforeItsToolsRun()
    {
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "echo", "{}"),
            TextRound("ok"));
        var order = new List<string>();
        var reasons = new List<FinishReason>();
        var inner = new ToolExecutor(
            new ToolCatalog([new EchoTool()]),
            new ToolExecutionOptions(ToolExecutionMode.Serial, 1));
        var turn = new StreamingTurn(
            client,
            new OrderingExecutor(order, inner),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            onModelResponse: (response, _) =>
            {
                order.Add("response");
                reasons.Add(response.Candidates[0].FinishReason);
                return Task.CompletedTask;
            });

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "echo")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(["response", "tool", "response"], order);
        Assert.Equal(FinishReason.ToolCalls, reasons[0]);
        Assert.Equal(FinishReason.Stop, reasons[1]);
        Assert.Equal("ok", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    [Fact]
    public async Task RunAsync_ExecutesToolBatchThenCompletes()
    {
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "echo", "{}"),
            TextRound("ok"));
        var turn = CreateTurn(client);

        var result = await turn.RunAsync(
            [new ChatMessage(ChatRole.User, "echo")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(2, result.ModelCallCount);
        Assert.Equal(1, result.ToolCallCount);
        var toolResult = result.Transcript.OfType<ToolResult>().Single();
        Assert.Equal("c1", toolResult.CallId);
        Assert.Equal("echoed:{}", toolResult.Text);
        Assert.Equal("ok", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    [Fact]
    public async Task RunAsync_UnlimitedBudgetAllowsToolRoundAndCompletion()
    {
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "echo", "{}"),
            TextRound("ok"));
        var turn = CreateTurn(client, TurnLimits.Unlimited);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "echo")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(2, result.ModelCallCount);
        Assert.Equal(1, result.ToolCallCount);
    }

    [Fact]
    public async Task RunAsync_ZeroToolBudgetStopsBeforeExecution()
    {
        var client = new ScriptedStreamingClient(
        [
            new ChatTextDelta(0, 0, ChatRole.Assistant, "partial"),
            JsonChatToolCallDelta(0, 1, "c1", "echo", "{}"),
            new ChatCandidateCompleted(0, FinishReason.ToolCalls)
        ]);
        var observer = new TestObserver();
        var turn = CreateTurn(client, new TurnLimits(2, 0, TimeSpan.FromSeconds(5)), observer);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "echo")]);

        Assert.Equal(TurnStopReason.ToolCallLimitReached, result.StopReason);
        Assert.Equal([(1, 0)], observer.CallCounts);
        Assert.Equal(0, result.ToolCallCount);
        Assert.DoesNotContain(result.Transcript, static item => item is ToolCall or ToolResult);
        Assert.Equal("partial", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    [Fact]
    public async Task RunAsync_StopsAtModelCallLimit()
    {
        var client = new ScriptedStreamingClient(ToolRound("c1", "echo", "{}"));
        var turn = CreateTurn(
            client,
            new TurnLimits(1, 8, TimeSpan.FromSeconds(5)));

        var result = await turn.RunAsync(
            [new ChatMessage(ChatRole.User, "loop")]);

        Assert.Equal(TurnStopReason.ModelCallLimitReached, result.StopReason);
        Assert.Equal(1, result.ModelCallCount);
        Assert.Equal(1, result.ToolCallCount);
    }

    [Fact]
    public async Task RunAsync_InterruptedToolCall_ReconcilesCancelledToolResults()
    {
        using var cts = new CancellationTokenSource();
        var client = new ScriptedStreamingClient(ToolRound("c_cancel", "cancel_tool", "{}"));
        var observer = new TestObserver();
        var cancellingTool = new CancellingTool(() =>
        {
            Assert.Equal([(1, 0), (1, 1)], observer.CallCounts);
            cts.Cancel();
        });
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([cancellingTool]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer);

        var result = await turn.RunAsync(
            [new ChatMessage(ChatRole.User, "test")],
            cts.Token);

        Assert.Equal(TurnStopReason.Interrupted, result.StopReason);
        Assert.Equal((result.ModelCallCount, result.ToolCallCount), observer.CallCounts[^1]);
        var call = result.Transcript.OfType<ToolCall>().Single();
        var toolResult = result.Transcript.OfType<ToolResult>().Single();
        Assert.Equal(call.CallId, toolResult.CallId);
        Assert.Equal(ToolResultStatus.Failure, toolResult.Status);
        Assert.Contains("interrupted", toolResult.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_ReportsUsageUpdatesToObserver()
    {
        var observer = new TestObserver();
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "echo", "{}", new TokenUsage(10, 5, 2)),
            TextRound("ok", new TokenUsage(20, 10, 4)));
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.True(observer.UsageUpdates.Count >= 2);
        Assert.Equal(20, observer.UsageUpdates[^1].Context?.InputTokenCount);
        Assert.Equal(10, observer.UsageUpdates[^1].Context?.OutputTokenCount);
        Assert.Equal(30, observer.UsageUpdates[^1].TurnCumulative?.InputTokenCount);
        Assert.Equal(20, result.Usage?.InputTokenCount);
        Assert.Equal(10, result.Usage?.OutputTokenCount);
        Assert.Equal(30, result.AccumulatedUsage?.InputTokenCount);
        Assert.Equal(15, result.AccumulatedUsage?.OutputTokenCount);
        Assert.Equal(6, result.AccumulatedUsage?.ReasoningTokenCount);
        var calls = Assert.Single(observer.ToolCallBatches);
        Assert.Equal("c1", Assert.Single(calls).CallId);
        Assert.Equal("echo", calls[0].Name);
        var results = Assert.Single(observer.ToolResultBatches);
        Assert.Equal("c1", Assert.Single(results).CallId);
        Assert.True(observer.ToolCallsBeforeResults);
    }

    [Fact]
    public async Task RunAsync_KeepsPartialStreamUsageOutOfTheContextFigure()
    {
        var observer = new TestObserver();
        ChatStreamEvent[] round =
        [
            new ChatUsageReceived(new TokenUsage(2, 1)),
            new ChatTextDelta(0, 0, ChatRole.Assistant, "done"),
            new ChatUsageReceived(new TokenUsage(702, 5)),
            new ChatCandidateCompleted(0, FinishReason.Stop)
        ];
        var turn = new StreamingTurn(
            new ScriptedStreamingClient(round),
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer);

        await turn.RunAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.Equal(new TokenUsage(702, 5), observer.UsageUpdates[^1].Context);
        Assert.All(
            observer.UsageUpdates.SkipLast(1),
            update => Assert.Null(update.Context));
        Assert.Equal(new TokenUsage(2, 1), observer.UsageUpdates[0].TurnCumulative);
    }

    [Fact]
    public async Task RunAsync_UpdatesContextEstimateAfterToolResults()
    {
        var observer = new TestObserver();
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "echo", """{"message":"hi"}""", new TokenUsage(10, 5)),
            TextRound("ok", new TokenUsage(20, 10)));
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer);

        await turn.RunAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.True(Assert.Single(observer.ContextEstimates) > 10);
        Assert.DoesNotContain(observer.UsageUpdates, update => update.Context?.OutputTokenCount == 0);
        Assert.Contains(observer.UsageUpdates, update => update.TurnCumulative?.InputTokenCount == 10
            && update.TurnCumulative.OutputTokenCount == 5);
    }

    [Fact]
    public async Task RunAsync_BasesTheContextEstimateOnTheReportedUsage()
    {
        var observer = new TestObserver();
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "echo", """{"message":"hi"}""", new TokenUsage(50_000, 100)),
            TextRound("ok", new TokenUsage(50_200, 10)));
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer);

        await turn.RunAsync([new ChatMessage(ChatRole.User, "hi")]);

        var estimate = Assert.Single(observer.ContextEstimates);
        Assert.InRange(estimate, 50_100, 50_200);
        Assert.Equal(2, observer.Anchors.Count);
        Assert.Equal(50_100, observer.Anchors[0].Tokens);
    }

    [Fact]
    public async Task RunAsync_EstimatesTheWholeListWhenTheEndpointReportsNoUsage()
    {
        var observer = new TestObserver();
        var client = new ScriptedStreamingClient(
            ToolRound("c1", "echo", """{"message":"hi"}"""),
            TextRound("ok"));
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer);

        await turn.RunAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.True(Assert.Single(observer.ContextEstimates) is > 0 and < 100);
        Assert.Empty(observer.Anchors);
    }

    [Fact]
    public async Task RunAsync_DoesNotNotifyToolCallsWhenTheRoundHasNone()
    {
        var observer = new TestObserver();
        var client = new ScriptedStreamingClient(TextRound("done"));
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer);

        await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Empty(observer.ToolCallBatches);
        Assert.Empty(observer.ToolResultBatches);
    }

    [Fact]
    public async Task RunAsync_PassesResolvedReasoningToTheClient()
    {
        var client = new ScriptedStreamingClient(TextRound("done"));
        var reasoning = new ReasoningOptions(ReasoningMode.Enabled, ReasoningEffort.High);
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            reasoning: reasoning);

        await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Same(reasoning, client.LastRequest?.Reasoning);
    }

    [Fact]
    public async Task RunAsync_StopsWhenCompactionIsExhausted()
    {
        var client = new ScriptedStreamingClient(TextRound("done"));
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            compactBeforeRound: (_, _) => Task.FromResult(
                new CompactionOutcome([], CompactionKind.Exhausted)));

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.ContextOverflow, result.StopReason);
        Assert.Equal(0, result.ModelCallCount);
        Assert.Null(client.LastRequest);
    }

    [Fact]
    public async Task RunAsync_RetriesRetryableModelFailureThenCompletes()
    {
        var observer = new TestObserver();
        var client = new FlakyStreamingClient(
            new DeepSeekException("slow down", statusCode: 429, retryAfter: TimeSpan.FromSeconds(8)),
            TextRound("done"));
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer,
            retry: InstantRetry());

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(1, result.ModelCallCount);
        Assert.Equal(2, client.RequestCount);
        Assert.Equal([(1, 0)], observer.CallCounts);
        var retry = Assert.Single(observer.Retries);
        Assert.Equal(1, retry.Attempt);
        Assert.Equal(TimeSpan.FromSeconds(8), retry.Delay);
        Assert.Equal("done", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    [Fact]
    public async Task RunAsync_ChargesUsageOfBrokenAttemptBeforeRetry()
    {
        var observer = new TestObserver();
        var client = new BreakingStreamingClient(
            [
                new ChatTextDelta(0, 0, ChatRole.Assistant, "par"),
                new ChatUsageReceived(new TokenUsage(100, 1, 1)),
                new ChatUsageReceived(new TokenUsage(100, 2, 2))
            ],
            new DeepSeekException("slow down", statusCode: 429),
            TextRound("done", new TokenUsage(100, 8, 3)));
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer,
            retry: InstantRetry());

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(new TokenUsage(100, 8, 3), result.Usage);
        Assert.Equal(new TokenUsage(200, 10, 5), result.AccumulatedUsage);
        Assert.Equal([2L, 3L], observer.ReportedReasoning);
    }

    [Fact]
    public async Task RunAsync_ChargesUsageOfBrokenAttemptWhenNotRetried()
    {
        var client = new BreakingStreamingClient(
            [new ChatUsageReceived(new TokenUsage(100, 1))],
            new DeepSeekException("bad model", statusCode: 400, errorCode: "invalid_request"),
            TextRound("unused"));
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            new TestObserver(),
            retry: InstantRetry());

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.Failed, result.StopReason);
        Assert.Equal(1, client.RequestCount);
        Assert.Equal(new TokenUsage(100, 1), result.AccumulatedUsage);
    }

    [Fact]
    public async Task RunAsync_CountsRepeatedUsageReportsOnce()
    {
        ChatStreamEvent[] round =
        [
            new ChatUsageReceived(new TokenUsage(100, 1, 1)),
            new ChatTextDelta(0, 0, ChatRole.Assistant, "done"),
            new ChatCandidateCompleted(0, FinishReason.Stop),
            new ChatUsageReceived(new TokenUsage(100, 9, 4))
        ];
        var observer = new TestObserver();
        var turn = CreateTurn(new ScriptedStreamingClient(round), observer: observer);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(new TokenUsage(100, 9, 4), result.Usage);
        Assert.Equal(result.Usage, result.AccumulatedUsage);
        Assert.Equal(result.AccumulatedUsage, observer.UsageUpdates[^1].TurnCumulative);
    }

    [Fact]
    public async Task RunAsync_DoesNotRetryClientErrors()
    {
        var client = new FlakyStreamingClient(
            new DeepSeekException("bad model", statusCode: 400, errorCode: "invalid_request"));
        var observer = new TestObserver();
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer,
            retry: InstantRetry());

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.Failed, result.StopReason);
        Assert.Equal(1, client.RequestCount);
        Assert.Equal("bad model", observer.Fault);
        Assert.Contains(
            result.Transcript,
            static item => item is ChatMessage message && message.Role == ChatRole.User);
    }

    [Fact]
    public async Task RunAsync_ForeignCancellationFailsTheTurnInsteadOfInterruptingIt()
    {
        // HttpClient reports its own timeout as a TaskCanceledException even
        // though the turn token was never cancelled.
        var client = new FlakyStreamingClient(new TaskCanceledException("The request timed out."));
        var observer = new TestObserver();
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer,
            retry: SessionRetryOptions.None);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.Failed, result.StopReason);
        Assert.Equal("The request timed out.", observer.Fault);
    }

    [Fact]
    public async Task RunAsync_GivesUpAfterMaximumRetries()
    {
        var client = new FlakyStreamingClient(
            new DeepSeekException("slow down", statusCode: 429));
        var observer = new TestObserver();
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer,
            retry: InstantRetry(maximumRetries: 2));

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.Failed, result.StopReason);
        Assert.Equal(3, client.RequestCount);
        Assert.Equal("slow down", observer.Fault);
    }

    [Fact]
    public async Task RunAsync_LengthStopsBeforeToolExecution()
    {
        var client = new ScriptedStreamingClient(
        [
            new ChatTextDelta(0, 0, ChatRole.Assistant, "cut"),
            JsonChatToolCallDelta(0, 1, "c1", "echo", "{}"),
            new ChatCandidateCompleted(0, FinishReason.Length)
        ]);
        var turn = CreateTurn(client);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.OutputTruncated, result.StopReason);
        Assert.Equal(0, result.ToolCallCount);
        Assert.DoesNotContain(result.Transcript, static item => item is ToolCall);
        Assert.Equal("cut", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    [Fact]
    public async Task RunAsync_ContentFilterStopsBeforeToolExecution()
    {
        var client = new ScriptedStreamingClient(
        [
            new ChatTextDelta(0, 0, ChatRole.Assistant, "blocked"),
            JsonChatToolCallDelta(0, 1, "c1", "echo", "{}"),
            new ChatCandidateCompleted(0, FinishReason.ContentFilter)
        ]);
        var turn = CreateTurn(client);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.ContentFiltered, result.StopReason);
        Assert.Equal(0, result.ToolCallCount);
        Assert.DoesNotContain(result.Transcript, static item => item is ToolCall or ToolResult);
        Assert.Equal("blocked", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    [Fact]
    public async Task RunAsync_UnknownFinishReasonFailsTheTurn()
    {
        var observer = new TestObserver();
        var client = new ScriptedStreamingClient(
        [
            new ChatCandidateCompleted(0, new FinishReason("MALFORMED_FUNCTION_CALL"))
        ]);
        var turn = new StreamingTurn(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal(TurnStopReason.Failed, result.StopReason);
        Assert.Equal(
            "Model stopped with finish reason 'MALFORMED_FUNCTION_CALL'.",
            observer.Fault);
    }

    [Fact]
    public async Task RunAsync_PausedRoundResumesWithItsContentAsTheLastAssistantTurn()
    {
        var state = new OpaqueReasoningState("test.server_block", "{\"type\":\"server_tool_use\"}"u8.ToArray());
        var client = new ScriptedStreamingClient(
            PausedRound(
                new ChatTextDelta(0, 0, ChatRole.Assistant, "searching"),
                new ChatReasoningStateReceived(0, 1, state)),
            TextRound("done"));
        var turn = CreateTurn(client);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "look it up")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(2, result.ModelCallCount);
        Assert.Equal(0, result.ToolCallCount);
        var resumed = client.LastRequest!.Items;
        Assert.Equal(3, resumed.Count);
        Assert.Equal("searching", Assert.IsType<ChatMessage>(resumed[1]).Text);
        Assert.Equal(state.Format, Assert.IsType<ChatReasoningItem>(resumed[2]).Content.State!.Format);
        Assert.Equal("done", Assert.IsType<ChatMessage>(result.Transcript[^1]).Text);
    }

    [Fact]
    public async Task RunAsync_PausedRoundDoesNotRunItsToolCalls()
    {
        var client = new ScriptedStreamingClient(
            PausedRound(
                new ChatTextDelta(0, 0, ChatRole.Assistant, "searching"),
                JsonChatToolCallDelta(0, 1, "c1", "echo", "{}")),
            TextRound("done"));
        var turn = CreateTurn(client);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "look it up")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(0, result.ToolCallCount);
        Assert.DoesNotContain(result.Transcript, static item => item is ToolCall or ToolResult);
    }

    [Fact]
    public async Task RunAsync_FailsWhenTheProviderKeepsPausing()
    {
        var observer = new TestObserver();
        var rounds = Enumerable.Range(0, CandidateRound.MaximumConsecutivePauses + 1)
            .Select(static _ => PausedRound(new ChatTextDelta(0, 0, ChatRole.Assistant, "more")))
            .ToArray();
        var turn = new StreamingTurn(
            new ScriptedStreamingClient(rounds),
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            TurnLimits.Unlimited,
            observer);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "look it up")]);

        Assert.Equal(TurnStopReason.Failed, result.StopReason);
        Assert.Equal(CandidateRound.MaximumConsecutivePauses + 1, result.ModelCallCount);
        Assert.Equal(CandidateRound.PauseLimitFault, observer.Fault);
    }

    [Fact]
    public async Task RunAsync_ToolRoundResetsThePauseCount()
    {
        var pauses = () => Enumerable.Range(0, CandidateRound.MaximumConsecutivePauses)
            .Select(static _ => PausedRound(new ChatTextDelta(0, 0, ChatRole.Assistant, "more")));
        var client = new ScriptedStreamingClient(
            [.. pauses(), ToolRound("c1", "echo", "{}"), .. pauses(), TextRound("done")]);
        var turn = CreateTurn(client, TurnLimits.Unlimited);

        var result = await turn.RunAsync([new ChatMessage(ChatRole.User, "look it up")]);

        Assert.Equal(TurnStopReason.Completed, result.StopReason);
        Assert.Equal(CandidateRound.MaximumConsecutivePauses * 2 + 2, result.ModelCallCount);
    }

    private static ChatStreamEvent[] PausedRound(params ChatStreamEvent[] content) =>
        [.. content, new ChatCandidateCompleted(0, ProviderFinishReason.PauseTurn)];

    private static SessionRetryOptions InstantRetry(int maximumRetries = 5) =>
        new(
            maximumRetries,
            (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            },
            () => 0);

    private static StreamingTurn CreateTurn(
        IStreamingChatClient client,
        TurnLimits? limits = null,
        ITurnObserver? observer = null) =>
        new(
            client,
            new ToolExecutor(
                new ToolCatalog([new EchoTool()]),
                new ToolExecutionOptions(ToolExecutionMode.Serial, 1)),
            limits ?? new TurnLimits(8, 8, TimeSpan.FromSeconds(5)),
            observer);

    private static ChatStreamEvent[] TextRound(string text, TokenUsage? usage = null)
    {
        var events = new List<ChatStreamEvent>
        {
            new ChatTextDelta(0, 0, ChatRole.Assistant, text),
            new ChatCandidateCompleted(0, FinishReason.Stop)
        };
        if (usage is not null)
        {
            events.Add(new ChatUsageReceived(usage));
        }

        return [.. events];
    }

    private static ChatStreamEvent[] ToolRound(string callId, string name, string arguments, TokenUsage? usage = null)
    {
        var events = new List<ChatStreamEvent>
        {
            JsonChatToolCallDelta(0, 0, callId, name, arguments),
            new ChatCandidateCompleted(0, FinishReason.ToolCalls)
        };
        if (usage is not null)
        {
            events.Add(new ChatUsageReceived(usage));
        }

        return [.. events];
    }

    private sealed class OrderingExecutor(List<string> order, IToolExecutor inner) : IToolExecutor
    {
        public IReadOnlyList<ToolDefinition> Definitions => inner.Definitions;

        public Task<IReadOnlyList<ToolResult>> ExecuteAsync(
            IEnumerable<ToolCall> calls,
            CancellationToken cancellationToken = default)
        {
            order.Add("tool");
            return inner.ExecuteAsync(calls, cancellationToken);
        }
    }

    private sealed class CancellingTool : ITool
    {
        private readonly Action _onExecute;

        public CancellingTool(Action onExecute)
        {
            _onExecute = onExecute;
            Definition = ToolDefinition.Json(
                "cancel_tool",
                ToolSchema.Parse("""{"type":"object","properties":{}}"""),
                "Cancels execution.");
        }

        public ToolDefinition Definition { get; }

        public ValueTask<ToolOutput> InvokeAsync(
            ToolCall call,
            CancellationToken cancellationToken = default)
        {
            _onExecute();
            cancellationToken.ThrowIfCancellationRequested();
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private sealed class TestObserver : ITurnObserver
    {
        public List<(int ModelCalls, int ToolCalls)> CallCounts { get; } = [];

        public void OnCallCountsUpdated(int modelCalls, int toolCalls) => CallCounts.Add((modelCalls, toolCalls));

        public List<int> ContextEstimates { get; } = [];

        public void OnContextEstimated(int tokens) => ContextEstimates.Add(tokens);

        public List<ContextAnchor> Anchors { get; } = [];

        public void OnContextAnchored(ContextAnchor anchor) => Anchors.Add(anchor);

        public List<(TokenUsage? Context, TokenUsage? TurnCumulative)> UsageUpdates { get; } = [];

        public List<IReadOnlyList<ToolCall>> ToolCallBatches { get; } = [];

        public List<IReadOnlyList<ToolResult>> ToolResultBatches { get; } = [];

        public bool ToolCallsBeforeResults { get; private set; }

        public List<SessionRetryAttempt> Retries { get; } = [];

        public List<long> ReportedReasoning { get; } = [];

        public void OnReasoningUsed(long tokens) => ReportedReasoning.Add(tokens);

        public void OnStreamEvent(ChatStreamEvent streamEvent) { }

        public void OnRetry(SessionRetryAttempt attempt) => Retries.Add(attempt);

        public void OnModelRoundClosed() { }

        public void OnToolCalls(IReadOnlyList<ToolCall> calls)
        {
            ToolCallsBeforeResults = ToolResultBatches.Count == 0;
            ToolCallBatches.Add(calls);
        }

        public void OnToolResults(IReadOnlyList<ToolResult> results)
        {
            ToolResultBatches.Add(results);
        }

        public void OnUsageUpdated(TokenUsage? contextUsage, TokenUsage? turnCumulativeUsage = null) =>
            UsageUpdates.Add((contextUsage, turnCumulativeUsage));

        public string? Fault { get; private set; }

        public void OnFault(string message) => Fault = message;
    }

    // The first request yields some events and then fails mid-stream; later
    // requests yield the success round.
    private sealed class BreakingStreamingClient(
        IReadOnlyList<ChatStreamEvent> brokenRound,
        Exception failure,
        IReadOnlyList<ChatStreamEvent> success) : IStreamingChatClient
    {
        public int RequestCount { get; private set; }

        public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
            ChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken = default)
        {
            RequestCount++;
            foreach (var streamEvent in RequestCount == 1 ? brokenRound : success)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return streamEvent;
                await Task.Yield();
            }

            if (RequestCount == 1)
            {
                throw failure;
            }
        }

        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("StreamingTurn uses StreamAsync.");
        }
    }

    private sealed class FlakyStreamingClient : IStreamingChatClient
    {
        private readonly Exception _failure;
        private readonly IReadOnlyList<ChatStreamEvent>? _success;

        public FlakyStreamingClient(Exception failure, IReadOnlyList<ChatStreamEvent>? success = null)
        {
            _failure = failure;
            _success = success;
        }

        public int RequestCount { get; private set; }

        public IAsyncEnumerable<ChatStreamEvent> StreamAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestCount++;
            if (_success is null || RequestCount == 1)
            {
                throw _failure;
            }

            return EnumerateAsync(_success, cancellationToken);
        }

        public Task<ChatResponse> CompleteAsync(
            ChatRequest request,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("StreamingTurn uses StreamAsync.");
        }

        private static async IAsyncEnumerable<ChatStreamEvent> EnumerateAsync(
            IReadOnlyList<ChatStreamEvent> events,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            foreach (var streamEvent in events)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return streamEvent;
                await Task.Yield();
            }
        }
    }
}
