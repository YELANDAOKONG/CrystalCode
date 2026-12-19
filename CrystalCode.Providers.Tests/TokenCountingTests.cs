using System.Net;
using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Anthropic;
using CrystalCode.Providers.Gemini;
using CrystalCode.Providers.Protocol.Interfaces;
using CrystalCode.Providers.Responses;

using Xunit;

namespace CrystalCode.Providers.Tests;

public sealed class TokenCountingTests
{
    private static readonly Uri Endpoint = new("https://example.test/custom/");

    private static ChatRequest Input() => new([new ChatMessage(ChatRole.User, "hello")]);

    [Theory]
    [InlineData("messages/count_tokens", "messages", "x-api-key")]
    [InlineData("responses/input_tokens", "input", "Authorization")]
    public async Task Count_UsesEffectiveInputWithoutReportingUsage(string path, string field, string header)
    {
        var handler = new RecordingHandler(JsonResponse.Create("""{"input_tokens":37}"""));
        using var http = new HttpClient(handler);
        var reports = 0;
        ProviderRequestContext Context() => new("session", null, _ => reports++)
        {
            NativeTools = JsonSerializer.SerializeToElement(new[] { new { name = "tool" } })
        };

        var overlay = JsonSerializer.SerializeToElement(new { model = "override", stream = true, temperature = 1 });
        var headers = new Dictionary<string, string> { ["X-Test"] = "custom" };
        using IDisposable client = field == "messages"
            ? new AnthropicProvider(new AnthropicOptions("key", "m", Endpoint)
            {
                TokenCounting = true,
                RequestBody = overlay,
                RequestContext = Context
            }, http, headers)
            : new ResponsesProvider(new ResponsesOptions("key", "m", Endpoint)
            {
                TokenCounting = true,
                RequestBody = overlay,
                RequestContext = Context
            }, http, headers);
        var counter = Assert.IsAssignableFrom<IInputTokenCounter<ChatRequest>>(client);
        Assert.True(counter.CanCountTokens);
        Assert.Null(handler.Request);
        Assert.Equal(37, await counter.CountInputTokensAsync(Input()));
        Assert.Equal(0, reports);
        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal(new Uri(Endpoint, path), handler.Request.RequestUri);
        Assert.True(handler.Request.Headers.Contains(header));
        Assert.Equal("custom", Assert.Single(handler.Request.Headers.GetValues("X-Test")));
        using var json = JsonDocument.Parse(handler.Body!);
        var root = json.RootElement;
        Assert.Equal("override", root.GetProperty("model").GetString());
        Assert.Contains("hello", root.GetProperty(field).GetRawText());
        Assert.Single(root.GetProperty("tools").EnumerateArray());
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.False(root.TryGetProperty("stream", out _));
        Assert.False(root.TryGetProperty("max_tokens", out _));
    }

    [Theory]
    [InlineData("gemini", "models/m:countTokens")]
    [InlineData("anthropic", "messages/count_tokens")]
    [InlineData("responses", "responses/input_tokens")]
    public async Task Count_IncludesInlineImages(string protocol, string path)
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            protocol == "gemini" ? """{"totalTokens":89}""" : """{"input_tokens":89}"""));
        using var http = new HttpClient(handler);
        using IDisposable client = protocol switch
        {
            "gemini" => new GeminiMultimodalProvider(new GeminiOptions("key", "m", Endpoint) { TokenCounting = true }, http),
            "anthropic" => new AnthropicMultimodalProvider(new AnthropicOptions("key", "m", Endpoint) { TokenCounting = true }, http),
            _ => new ResponsesMultimodalProvider(new ResponsesOptions("key", "m", Endpoint) { TokenCounting = true }, http)
        };
        var counter = Assert.IsAssignableFrom<IInputTokenCounter<MultimodalChatRequest>>(client);
        var input = new MultimodalChatRequest([new MultimodalMessage(MultimodalChatRole.User,
            [new TextContent("inspect"), new ImageContent(new ImageMedia(
                new InlineMediaSource(new byte[] { 1, 2, 3 }), new MediaMimeType("image/png")))])]);

        Assert.Equal(89, await counter.CountInputTokensAsync(input));
        Assert.Equal(new Uri(Endpoint, path), handler.Request!.RequestUri);
        Assert.Contains("AQID", handler.Body);
        if (protocol == "gemini")
        {
            Assert.True(handler.Request.Headers.Contains("x-goog-api-key"));
            using var json = JsonDocument.Parse(handler.Body!);
            var content = json.RootElement.GetProperty("generateContentRequest");
            Assert.Equal("models/m", content.GetProperty("model").GetString());
            Assert.Single(content.GetProperty("contents").EnumerateArray());
        }
    }

    [Fact]
    public async Task Enabled_GenerationSendsOnlyOneGenerationRequest()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"candidates":[{"content":{"parts":[{"text":"done"}]},"finishReason":"STOP"}]}"""));
        using var http = new HttpClient(handler);
        using var client = new GeminiProvider(new GeminiOptions("key", "m", Endpoint) { TokenCounting = true }, http);

        await client.CompleteAsync(Input());

        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(new Uri(Endpoint, "models/m:generateContent"), handler.Request!.RequestUri);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Count_MapsTimeoutAndTransportErrors(bool timeout)
    {
        using var http = new HttpClient(new FailingCountHandler(timeout));
        using var client = new GeminiProvider(new GeminiOptions("key", "m") { TokenCounting = true }, http);
        IInputTokenCounter<ChatRequest> counter = client;
        var error = await Assert.ThrowsAsync<GeminiException>(() => counter.CountInputTokensAsync(Input()));
        Assert.Equal(timeout ? "timeout" : null, error.ErrorCode);
        Assert.DoesNotContain("private information", error.ToString());
    }

    [Fact]
    public async Task DisabledOrCancelled_DoesNotSend()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var disabled = new GeminiProvider(new GeminiOptions("key", "m"), http);
        IInputTokenCounter<ChatRequest> counter = disabled;
        Assert.False(counter.CanCountTokens);
        await Assert.ThrowsAsync<InvalidOperationException>(() => counter.CountInputTokensAsync(Input()));
        using var enabled = new GeminiProvider(new GeminiOptions("key", "m") { TokenCounting = true }, http);
        counter = enabled;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            counter.CountInputTokensAsync(Input(), new CancellationToken(true)));
        Assert.Null(handler.Request);
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"totalTokens":-1}""")]
    [InlineData("""{"totalTokens":"1"}""")]
    [InlineData("""{"totalTokens":1.2}""")]
    [InlineData("""{"totalTokens":2147483648}""")]
    public async Task Count_RejectsInvalidCounts(string body)
    {
        using var http = new HttpClient(new RecordingHandler(JsonResponse.Create(body)));
        using var client = new GeminiProvider(new GeminiOptions("key", "m") { TokenCounting = true }, http);
        IInputTokenCounter<ChatRequest> counter = client;
        await Assert.ThrowsAsync<GeminiException>(() => counter.CountInputTokensAsync(Input()));
    }

    [Fact]
    public async Task Count_PreservesRateLimitWithoutEchoingBody()
    {
        var response = JsonResponse.Create("private information", HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new(TimeSpan.FromSeconds(5));
        using var http = new HttpClient(new RecordingHandler(response));
        using var client = new GeminiProvider(new GeminiOptions("key", "m") { TokenCounting = true }, http);
        IInputTokenCounter<ChatRequest> counter = client;
        var error = await Assert.ThrowsAsync<GeminiException>(() => counter.CountInputTokensAsync(Input()));
        Assert.Equal(429, error.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), error.RetryAfter);
        Assert.DoesNotContain("private information", error.ToString());
    }
}
