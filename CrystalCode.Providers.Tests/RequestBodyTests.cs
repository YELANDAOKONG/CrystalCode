using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using CrystalCode.Providers.Anthropic;
using CrystalCode.Providers.DeepSeek;
using CrystalCode.Providers.Gemini;
using CrystalCode.Providers.Ollama;
using CrystalCode.Providers.OpenAI;
using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Responses;

using Xunit;

namespace CrystalCode.Providers.Tests;

public sealed class RequestBodyTests
{
    [Fact]
    public void Apply_MergesObjectsReplacesValuesAndRemovesNulls()
    {
        using var overlay = JsonDocument.Parse(
            """{"temperature":0.2,"gen":{"top_p":0.5},"remove":null,"list":[1]}""");
        var body = """{"model":"m","remove":1,"gen":{"keep":true},"list":[9,9]}"""u8.ToArray();

        using var merged = JsonDocument.Parse(RequestBodyOverlay.Apply(body, overlay.RootElement));
        var root = merged.RootElement;

        Assert.Equal("m", root.GetProperty("model").GetString());
        Assert.Equal(0.2, root.GetProperty("temperature").GetDouble());
        Assert.False(root.TryGetProperty("remove", out _));
        Assert.True(root.GetProperty("gen").GetProperty("keep").GetBoolean());
        Assert.Equal(0.5, root.GetProperty("gen").GetProperty("top_p").GetDouble());
        Assert.Equal(1, Assert.Single(root.GetProperty("list").EnumerateArray().ToArray()).GetInt32());
    }

    [Fact]
    public void Apply_DoesNotWriteANestedNullWhereThereIsNothingToRemove()
    {
        using var overlay = JsonDocument.Parse("""{"gen":{"top_p":null,"keep":1}}""");
        var body = """{"model":"m"}"""u8.ToArray();

        using var merged = JsonDocument.Parse(RequestBodyOverlay.Apply(body, overlay.RootElement));

        var gen = merged.RootElement.GetProperty("gen");
        Assert.False(gen.TryGetProperty("top_p", out _));
        Assert.Equal(1, gen.GetProperty("keep").GetInt32());
    }

    [Fact]
    public void Apply_WithoutOverlay_ReturnsTheSameBytes()
    {
        var body = """{"a":1}"""u8.ToArray();

        Assert.Same(body, RequestBodyOverlay.Apply(body, null));
    }

    [Fact]
    public async Task TextClients_SendTheBodyOverlay()
    {
        using var body = JsonDocument.Parse("""{"x_extra":"yes","stream":null}""");
        var element = body.RootElement;
        var user = new ChatRequest([new ChatMessage(ChatRole.User, "hello")]);
        var uri = new Uri("https://example.test/v1/");
        const string compatible = """{"choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}""";
        const string gemini = """{"candidates":[{"content":{"parts":[{"text":"ok"}]},"finishReason":"STOP"}]}""";

        var cases = new (string Response, Func<HttpClient, IStreamingChatClient> Create)[]
        {
            (compatible, http => new OpenAIProvider(new OpenAIOptions("k", "m") { RequestBody = element }, http)),
            (compatible, http => new DeepSeekProvider(new DeepSeekOptions("k", "m") { RequestBody = element }, http)),
            (gemini, http => new GeminiProvider(new GeminiOptions("k", "m") { RequestBody = element }, http)),
            (
                """{"content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","usage":{"input_tokens":1,"output_tokens":1}}""",
                http => new AnthropicProvider(new AnthropicOptions("k", "m", uri) { RequestBody = element }, http)),
            (
                """{"message":{"role":"assistant","content":"ok"},"done":true,"done_reason":"stop"}""",
                http => new OllamaProvider(new OllamaOptions("m") { RequestBody = element }, http)),
            (
                """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}""",
                http => new ResponsesProvider(new ResponsesOptions("k", "m", uri) { RequestBody = element }, http))
        };

        foreach (var (response, create) in cases)
        {
            var handler = new RecordingHandler(JsonResponse.Create(response));
            using var http = new HttpClient(handler);
            var client = create(http);
            try
            {
                await client.CompleteAsync(user);
            }
            finally
            {
                (client as IDisposable)?.Dispose();
            }

            using var sent = JsonDocument.Parse(handler.Body!);
            Assert.Equal("yes", sent.RootElement.GetProperty("x_extra").GetString());
        }
    }

    [Fact]
    public async Task MultimodalClients_SendTheBodyOverlay()
    {
        using var body = JsonDocument.Parse("""{"x_extra":"yes"}""");
        var request = new MultimodalChatRequest(
            [new MultimodalMessage(MultimodalChatRole.User, [new TextContent("hello")])]);
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}]}"""));
        using var http = new HttpClient(handler);
        using var openAi = new OpenAIMultimodalProvider(
            new OpenAIOptions("k", "m") { RequestBody = body.RootElement }, http);

        await openAi.CompleteAsync(request);

        using var sent = JsonDocument.Parse(handler.Body!);
        Assert.Equal("yes", sent.RootElement.GetProperty("x_extra").GetString());

        var geminiHandler = new RecordingHandler(JsonResponse.Create(
            """{"candidates":[{"content":{"parts":[{"text":"ok"}]},"finishReason":"STOP"}]}"""));
        using var geminiHttp = new HttpClient(geminiHandler);
        using var gemini = new GeminiMultimodalProvider(
            new GeminiOptions("k", "m") { RequestBody = body.RootElement }, geminiHttp, null);

        await gemini.CompleteAsync(request);

        using var geminiSent = JsonDocument.Parse(geminiHandler.Body!);
        Assert.Equal("yes", geminiSent.RootElement.GetProperty("x_extra").GetString());
    }

    [Theory]
    [InlineData("""{"temperature":0.2}""")]
    [InlineData("""{"topP":0.9}""")]
    [InlineData("""{"anything":1}""")]
    public void ModelOptions_AreRejectedByEveryBuiltInAdapter(string json)
    {
        using var options = JsonDocument.Parse(json);
        var element = options.RootElement;

        Assert.Throws<ArgumentException>(() => new OpenAIOptions("k", "m", modelOptions: element));
        Assert.Throws<ArgumentException>(() => new DeepSeekOptions("k", "m", modelOptions: element));
        Assert.Throws<ArgumentException>(() => new GeminiOptions("k", "m", modelOptions: element));
        Assert.Throws<ArgumentException>(() => new OllamaOptions("m", modelOptions: element));
        Assert.Throws<ArgumentException>(() => new AnthropicOptions("k", "m", new Uri("https://example.test/"), modelOptions: element));
        Assert.Throws<ArgumentException>(() => new ResponsesOptions("k", "m", new Uri("https://example.test/"), modelOptions: element));
    }
}
