using System.Text;

using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.OpenAI;

using Xunit;

namespace CrystalCode.Providers.Tests.OpenAI;

public sealed class OpenAIProviderTests
{
    [Fact]
    public async Task CompleteAsync_OmitsAuthorizationWhenKeyIsEmpty()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"choices":[{"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions(
            string.Empty,
            "local-model",
            new Uri("http://localhost:9000/v1/")), http);

        await provider.CompleteAsync(new ChatRequest(
            [new ChatMessage(ChatRole.User, "hi")]));

        Assert.Null(handler.Request!.Headers.Authorization);
    }

    [Fact]
    public async Task CompleteAsync_WritesMaxCompletionTokensAndOrganization()
    {
        var handler = new RecordingHandler(
            JsonResponse.Create(
                """
                {
                  "choices": [
                    {
                      "message": { "role": "assistant", "content": "done" },
                      "finish_reason": "stop"
                    }
                  ]
                }
                """));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(
            new OpenAIOptions(
                "test-key",
                "gpt-5.6-sol",
                organization: "org_test",
                maxTokens: 256),
            http);

        var response = await provider.CompleteAsync(
            new ChatRequest(
                [new ChatMessage(ChatRole.User, "Hi")],
                reasoning: new ReasoningOptions(effort: ReasoningEffort.Minimal)));

        Assert.NotNull(handler.Request);
        Assert.Equal(
            new Uri("https://api.openai.com/v1/chat/completions"),
            handler.Request.RequestUri);
        Assert.Equal("org_test", handler.Request.Headers.GetValues("OpenAI-Organization").Single());
        Assert.Equal("Crystal Code", handler.Request.Headers.UserAgent.ToString());
        Assert.Contains("\"max_completion_tokens\":256", handler.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"max_tokens\"", handler.Body, StringComparison.Ordinal);
        Assert.Contains("\"reasoning_effort\":\"minimal\"", handler.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"thinking\"", handler.Body, StringComparison.Ordinal);
        Assert.Equal("done", Assert.IsType<ChatMessage>(response.Candidates[0].Items[0]).Text);
    }

    [Fact]
    public async Task CompleteAsync_ForwardsMaximumAndOtherEfforts()
    {
        var maximum = await SendEffort(ReasoningEffort.Maximum);
        Assert.Contains("\"reasoning_effort\":\"maximum\"", maximum, StringComparison.Ordinal);

        var custom = await SendEffort(new ReasoningEffort("ultra"));
        Assert.Contains("\"reasoning_effort\":\"ultra\"", custom, StringComparison.Ordinal);

        static async Task<string?> SendEffort(ReasoningEffort effort)
        {
            var handler = new RecordingHandler(
                JsonResponse.Create(
                    """
                    {
                      "choices": [
                        {
                          "message": { "role": "assistant", "content": "done" },
                          "finish_reason": "stop"
                        }
                      ]
                    }
                    """));
            using var http = new HttpClient(handler);
            using var provider = new OpenAIProvider(
                new OpenAIOptions("test-key", "gpt-5.6-sol", maxTokens: 256),
                http);
            await provider.CompleteAsync(new ChatRequest(
                [new ChatMessage(ChatRole.User, "Hi")],
                reasoning: new ReasoningOptions(effort: effort)));
            return handler.Body;
        }
    }

    [Fact]
    public async Task CompleteAsync_ReplaysReadableReasoningAsTextWhenReplayDisabled()
    {
        var handler = new RecordingHandler(
            JsonResponse.Create(
                """
                {
                  "choices": [
                    {
                      "message": { "role": "assistant", "content": "done" },
                      "finish_reason": "stop"
                    }
                  ]
                }
                """));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(
            new OpenAIOptions("test-key", "gpt-5.6-sol"),
            http);

        await provider.CompleteAsync(
            new ChatRequest(
            [
                new ChatMessage(ChatRole.User, "Hi"),
                new ChatReasoningItem(
                    new ReasoningContent(
                        [new ReasoningText("thought", ReasoningTextKind.Trace)],
                        new OpaqueReasoningState(
                            "openai.reasoning_content",
                            Encoding.UTF8.GetBytes("thought")))),
                new ChatMessage(ChatRole.Assistant, "answer")
            ]));

        Assert.Contains("\"content\":\"thought\\n\\nanswer\"", handler.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"reasoning_content\"", handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_WritesReasoningContentWhenReplayEnabled()
    {
        var handler = new RecordingHandler(
            JsonResponse.Create(
                """
                {
                  "choices": [
                    {
                      "message": { "role": "assistant", "content": "done" },
                      "finish_reason": "stop"
                    }
                  ]
                }
                """));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(
            new OpenAIOptions("test-key", "gpt-5.6-sol", replayReasoningContent: true),
            http);

        await provider.CompleteAsync(
            new ChatRequest(
            [
                new ChatMessage(ChatRole.User, "Hi"),
                new ChatReasoningItem(
                    new ReasoningContent(
                        [new ReasoningText("thought", ReasoningTextKind.Trace)])),
                new ChatMessage(ChatRole.Assistant, "earlier")
            ]));

        Assert.Contains("\"reasoning_content\":\"thought\"", handler.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "\"content\":null")]
    [InlineData(true, "\"content\":\"\"")]
    public async Task CompleteAsync_WritesToolOnlyAssistantContentPerOption(
        bool requireAssistantContent,
        string expected)
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"choices":[{"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(
            new OpenAIOptions("test-key", "gpt-test", requireAssistantContent: requireAssistantContent),
            http);

        await provider.CompleteAsync(new ChatRequest(
        [
            new ChatMessage(ChatRole.User, "read"),
            JsonToolCall("call_1", "read", "{}"),
            new ToolResult("call_1", "data")
        ]));

        Assert.Contains(expected, handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_RejectsUnmatchedToolCall()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions("test-key", "gpt-test"), http);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new ChatRequest(
            [
                new ChatMessage(ChatRole.User, "read"),
                JsonToolCall("call_1", "read", "{}")
            ])));

        Assert.Contains("missing a tool result for 'call_1'", exception.Message, StringComparison.Ordinal);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task CompleteAsync_RejectsTextToolInput()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(
            new OpenAIOptions("test-key", "gpt-test"),
            http);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new ChatRequest(
                [new ChatMessage(ChatRole.User, "capture")],
                [ToolDefinition.Text("capture", "Captures text input.")])));

        Assert.Contains(
            "does not support text tool input",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task CompleteAsync_RejectsTextToolCallInHistory()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(
            new OpenAIOptions("test-key", "gpt-test"),
            http);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new ChatRequest(
            [
                new ChatMessage(ChatRole.User, "capture"),
                new ToolCall(
                    "call_1",
                    "capture",
                    "raw text",
                    ToolInputKind.Text),
                new ToolResult("call_1", "ok")
            ])));

        Assert.Contains(
            "does not support text tool input",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task StreamAsync_CoalescesRepeatedUsage()
    {
        var handler = new RecordingHandler(JsonResponse.CreateStream(
            """
            data: {"choices":[{"index":0,"delta":{"role":"assistant","content":""},"finish_reason":null}],"usage":{"prompt_tokens":15,"completion_tokens":0,"total_tokens":15}}

            data: {"choices":[{"index":0,"delta":{"content":"Hi"},"finish_reason":null}],"usage":{"prompt_tokens":15,"completion_tokens":1,"total_tokens":16}}

            data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":15,"completion_tokens":2,"total_tokens":17}}

            data: [DONE]

            """));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions("test-key", "gpt-test"), http);
        var events = new List<ChatStreamEvent>();

        await foreach (var streamEvent in provider.StreamAsync(
            new ChatRequest([new ChatMessage(ChatRole.User, "Hi")])))
        {
            events.Add(streamEvent);
        }

        var usage = Assert.Single(events.OfType<ChatUsageReceived>());
        Assert.Equal(new TokenUsage(15, 2), usage.Usage);
        Assert.IsType<ChatUsageReceived>(events[^1]);
    }

    [Theory]
    [InlineData("{}", 2)]
    [InlineData("{\"reasoning_tokens\":0}", 0)]
    public async Task StreamAsync_MergesUsageFieldsAcrossTheFinishFrame(string finalDetails, long reasoning)
    {
        var handler = new RecordingHandler(JsonResponse.CreateStream(
            $$$"""
            data: {"choices":[{"index":0,"delta":{"content":"Hi"}}],"usage":{"prompt_tokens":15,"completion_tokens":2,"completion_tokens_details":{"reasoning_tokens":2} } }

            data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":15,"completion_tokens":3}}

            data: {"choices":[],"usage":{"completion_tokens":4,"completion_tokens_details":{{{finalDetails}}}}}

            data: [DONE]

            """));
        var reports = new List<ProviderRequestUsage>();
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions("test-key", "gpt-test")
        {
            RequestContext = () => new("session", null, reports.Add)
        }, http);
        var events = new List<ChatStreamEvent>();

        await foreach (var item in provider.StreamAsync(new ChatRequest([new ChatMessage(ChatRole.User, "Hi")])))
        {
            events.Add(item);
        }

        Assert.Equal(new TokenUsage(15, 4, reasoning), Assert.Single(events.OfType<ChatUsageReceived>()).Usage);
        Assert.Equal(new ProviderRequestUsage(1, InputTokens: 15, OutputTokens: 4, ReasoningTokens: reasoning),
            Assert.Single(reports));
    }

    [Fact]
    public async Task StreamAsync_ReportsSingleFinalUsage()
    {
        var handler = new RecordingHandler(JsonResponse.CreateStream(
            """
            data: {"choices":[{"index":0,"delta":{"role":"assistant","content":"Hi"},"finish_reason":null}],"usage":null}

            data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}],"usage":null}

            data: {"choices":[],"usage":{"prompt_tokens":9,"completion_tokens":3,"total_tokens":12}}

            data: [DONE]

            """));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions("test-key", "gpt-test"), http);
        var events = new List<ChatStreamEvent>();

        await foreach (var streamEvent in provider.StreamAsync(
            new ChatRequest([new ChatMessage(ChatRole.User, "Hi")])))
        {
            events.Add(streamEvent);
        }

        var usage = Assert.Single(events.OfType<ChatUsageReceived>());
        Assert.Equal(new TokenUsage(9, 3), usage.Usage);
        Assert.IsType<ChatUsageReceived>(events[^1]);
    }

    [Fact]
    public async Task StreamAsync_EmptyOpeningContentDoesNotPrecedeReasoning()
    {
        var handler = new RecordingHandler(JsonResponse.CreateStream(
            """
            data: {"choices":[{"index":0,"delta":{"role":"assistant","content":""},"finish_reason":null}]}

            data: {"choices":[{"index":0,"delta":{"reasoning_content":"think"},"finish_reason":null}]}

            data: {"choices":[{"index":0,"delta":{"content":"Hi"},"finish_reason":null}]}

            data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

            data: [DONE]

            """));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions("test-key", "gpt-test"), http);
        var events = new List<ChatStreamEvent>();

        await foreach (var streamEvent in provider.StreamAsync(
            new ChatRequest([new ChatMessage(ChatRole.User, "Hi")])))
        {
            events.Add(streamEvent);
        }

        var reasoning = Assert.Single(events.OfType<ChatReasoningTextDelta>());
        var text = Assert.Single(events.OfType<ChatTextDelta>());
        Assert.True(reasoning.ItemIndex < text.ItemIndex);
    }

    [Fact]
    public async Task StreamAsync_IgnoresARepeatedFinishReasonAndKeepsUsage()
    {
        var handler = new RecordingHandler(JsonResponse.CreateStream(
            """
            data: {"choices":[{"index":0,"delta":{"content":"Hi"},"finish_reason":"stop"}]}

            data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":4,"completion_tokens":1,"total_tokens":5}}

            data: [DONE]

            """));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions("test-key", "gpt-test"), http);
        var events = new List<ChatStreamEvent>();

        await foreach (var streamEvent in provider.StreamAsync(
            new ChatRequest([new ChatMessage(ChatRole.User, "Hi")])))
        {
            events.Add(streamEvent);
        }

        Assert.Equal(FinishReason.Stop, Assert.Single(events.OfType<ChatCandidateCompleted>()).FinishReason);
        Assert.Equal(new TokenUsage(4, 1), Assert.Single(events.OfType<ChatUsageReceived>()).Usage);
    }

    [Fact]
    public async Task StreamAsync_RejectsADifferentSecondFinishReason()
    {
        var handler = new RecordingHandler(JsonResponse.CreateStream(
            """
            data: {"choices":[{"index":0,"delta":{"content":"Hi"},"finish_reason":"stop"}]}

            data: {"choices":[{"index":0,"delta":{},"finish_reason":"length"}]}

            data: [DONE]

            """));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions("test-key", "gpt-test"), http);

        var exception = await Assert.ThrowsAsync<OpenAIException>(async () =>
        {
            await foreach (var streamEvent in provider.StreamAsync(
                new ChatRequest([new ChatMessage(ChatRole.User, "Hi")])))
            {
                _ = streamEvent;
            }
        });

        Assert.Contains("completed a candidate more than once", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_ReadsARefusalAsAFilteredAnswer()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"choices":[{"index":0,"message":{"role":"assistant","content":null,"refusal":"I cannot help with that."},"finish_reason":"stop"}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions("test-key", "gpt-test"), http);

        var response = await provider.CompleteAsync(new ChatRequest([new ChatMessage(ChatRole.User, "x")]));

        var candidate = Assert.Single(response.Candidates);
        Assert.Equal(FinishReason.ContentFilter, candidate.FinishReason);
        Assert.Equal("I cannot help with that.", Assert.IsType<ChatMessage>(Assert.Single(candidate.Items)).Text);
    }

    [Fact]
    public async Task StreamAsync_ReadsARefusalDeltaAsAFilteredAnswer()
    {
        var handler = new RecordingHandler(JsonResponse.CreateStream(
            "data: {\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"refusal\":\"No.\"},\"finish_reason\":null}]}\n\n"
            + "data: {\"choices\":[{\"index\":0,\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n"));
        using var http = new HttpClient(handler);
        using var provider = new OpenAIProvider(new OpenAIOptions("test-key", "gpt-test"), http);
        var events = new List<ChatStreamEvent>();

        await foreach (var item in provider.StreamAsync(new ChatRequest([new ChatMessage(ChatRole.User, "x")])))
        {
            events.Add(item);
        }

        Assert.Equal("No.", string.Concat(events.OfType<ChatTextDelta>().Select(static delta => delta.Text)));
        Assert.Equal(FinishReason.ContentFilter, Assert.Single(events.OfType<ChatCandidateCompleted>()).FinishReason);
    }
}
