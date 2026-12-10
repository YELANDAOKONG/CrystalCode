using System.Text.Json;

using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Gemini;

using Xunit;

namespace CrystalCode.Providers.Tests.Gemini;

public sealed class GeminiMultimodalProviderTests
{
    [Fact]
    public async Task StreamAsync_ReportsUsageWhenTheFirstUsageFrameArrivesAfterCompletion()
    {
        var handler = new RecordingHandler(JsonResponse.CreateStream(
            """
            data: {"candidates":[{"index":0,"content":{"parts":[{"text":"done"}]},"finishReason":"STOP"}]}

            data: {"usageMetadata":{"promptTokenCount":100,"candidatesTokenCount":18,"thoughtsTokenCount":12}}

            """));
        var reports = new List<ProviderRequestUsage>();
        using var http = new HttpClient(handler);
        using var provider = new GeminiMultimodalProvider(new GeminiOptions("test-key", "gemini-test")
        {
            RequestContext = () => new("session", null, reports.Add)
        }, http);
        var events = new List<MultimodalChatStreamEvent>();

        await foreach (var item in provider.StreamAsync(new MultimodalChatRequest(
            [new MultimodalMessage(MultimodalChatRole.User, [new TextContent("hello")])])))
        {
            events.Add(item);
        }

        Assert.Single(events.OfType<MultimodalChatCandidateCompleted>());
        Assert.Equal(new TokenUsage(100, 30, 12), Assert.Single(events.OfType<MultimodalChatUsageReceived>()).Usage);
        Assert.Equal(new ProviderRequestUsage(1, InputTokens: 100, OutputTokens: 30, ReasoningTokens: 12),
            Assert.Single(reports));
    }

    [Fact]
    public async Task CompleteAsync_WritesInlineImagePart()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"candidates":[{"content":{"parts":[{"text":"done"}]},"finishReason":"STOP"}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new GeminiMultimodalProvider(
            new GeminiOptions("test-key", "gemini-test"), http);

        var response = await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User,
            [
                new TextContent("inspect"),
                new ImageContent(new ImageMedia(
                    new InlineMediaSource(new byte[] { 1, 2, 3 }),
                    new MediaMimeType("image/png")))
            ])
        ]));

        Assert.Contains("\"inlineData\"", handler.Body, StringComparison.Ordinal);
        Assert.Contains("AQID", handler.Body, StringComparison.Ordinal);
        Assert.Equal("done", Assert.IsType<TextContent>(
            Assert.IsType<MultimodalMessage>(response.Candidates[0].Items[0]).Contents[0]).Text);
    }

    [Fact]
    public async Task CompleteAsync_WritesFunctionResponseImageParts()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"candidates":[{"content":{"parts":[{"text":"done"}]},"finishReason":"STOP"}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new GeminiMultimodalProvider(
            new GeminiOptions("test-key", "gemini-test"), http);

        await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User, [new TextContent("inspect")]),
            JsonMultimodalToolCall("call_1", "render", "{}"),
            new MultimodalToolResult(
                "call_1",
                [
                    new TextContent("rendered"),
                    new ImageContent(new ImageMedia(
                        new InlineMediaSource(new byte[] { 1, 2, 3 }),
                        new MediaMimeType("image/png")))
                ])
        ]));

        var body = handler.Body ?? throw new InvalidOperationException("Request body was empty.");
        using var document = JsonDocument.Parse(body);
        JsonElement? functionResponse = null;
        foreach (var content in document.RootElement.GetProperty("contents").EnumerateArray())
        {
            foreach (var part in content.GetProperty("parts").EnumerateArray())
            {
                if (part.TryGetProperty("functionResponse", out var response))
                {
                    functionResponse = response;
                }
            }
        }

        var found = Assert.NotNull(functionResponse);
        Assert.Equal("rendered", found.GetProperty("response").GetProperty("result").GetString());
        var inline = found.GetProperty("parts")[0].GetProperty("inlineData");
        Assert.Equal("image/png", inline.GetProperty("mimeType").GetString());
        Assert.Equal("AQID", inline.GetProperty("data").GetString());
        Assert.DoesNotContain("crystal-image", handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_RejectsJsonOutput()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = new GeminiMultimodalProvider(
            new GeminiOptions("test-key", "gemini-test"),
            http);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new MultimodalChatRequest(
                [new MultimodalMessage(MultimodalChatRole.User, [new TextContent("json")])],
                jsonOutput: JsonResponse.OutputSchema())));

        Assert.Contains("does not support a JSON output schema", exception.Message, StringComparison.Ordinal);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task CompleteAsync_WritesAudioVideoAndFileParts()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"candidates":[{"content":{"parts":[{"text":"done"}]},"finishReason":"STOP"}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new GeminiMultimodalProvider(
            new GeminiOptions("test-key", "gemini-4-hydrogen"), http);

        await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User,
            [
                new TextContent("listen"),
                new AudioContent(new AudioMedia(
                    new InlineMediaSource(new byte[] { 1, 2, 3 }), new MediaMimeType("audio/mp3"))),
                new VideoContent(new VideoMedia(
                    new UriMediaSource(new Uri("https://example.com/v.mp4")), new MediaMimeType("video/mp4"))),
                new FileContent(new FileMedia(
                    new InlineMediaSource(new byte[] { 4, 5, 6 }), new MediaMimeType("application/pdf"), "a.pdf"))
            ])
        ]));

        using var document = JsonDocument.Parse(handler.Body!);
        var parts = document.RootElement.GetProperty("contents")[0].GetProperty("parts");
        Assert.Equal("audio/mp3", parts[1].GetProperty("inlineData").GetProperty("mimeType").GetString());
        Assert.Equal("AQID", parts[1].GetProperty("inlineData").GetProperty("data").GetString());
        Assert.Equal("https://example.com/v.mp4", parts[2].GetProperty("fileData").GetProperty("fileUri").GetString());
        Assert.Equal("video/mp4", parts[2].GetProperty("fileData").GetProperty("mimeType").GetString());
        Assert.Equal("application/pdf", parts[3].GetProperty("inlineData").GetProperty("mimeType").GetString());
        Assert.DoesNotContain("crystal-media", handler.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gemini-4-hydrogen", true)]
    [InlineData("gemini-2.5-flash-lite", false)]
    public async Task CompleteAsync_WritesFunctionResponseAudioParts(string model, bool nested)
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"candidates":[{"content":{"parts":[{"text":"done"}]},"finishReason":"STOP"}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new GeminiMultimodalProvider(
            new GeminiOptions("test-key", model), http);

        await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User, [new TextContent("record")]),
            JsonMultimodalToolCall("call_1", "record", "{}"),
            new MultimodalToolResult("call_1",
            [
                new TextContent("recorded"),
                new AudioContent(new AudioMedia(
                    new InlineMediaSource(new byte[] { 1, 2, 3 }), new MediaMimeType("audio/wav")))
            ])
        ]));

        using var document = JsonDocument.Parse(handler.Body!);
        var parts = document.RootElement.GetProperty("contents")[2].GetProperty("parts");
        var response = parts[0].GetProperty("functionResponse");
        Assert.Equal("recorded", response.GetProperty("response").GetProperty("result").GetString());
        var audio = nested ? response.GetProperty("parts")[0] : parts[1];
        Assert.Equal("audio/wav", audio.GetProperty("inlineData").GetProperty("mimeType").GetString());
    }

    [Fact]
    public async Task CompleteAsync_RejectsAnUnsupportedMediaType()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = new GeminiMultimodalProvider(
            new GeminiOptions("test-key", "gemini-4-hydrogen"), http);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new MultimodalChatRequest(
            [
                new MultimodalMessage(MultimodalChatRole.User,
                [
                    new AudioContent(new AudioMedia(
                        new InlineMediaSource(new byte[] { 1 }), new MediaMimeType("audio/midi")))
                ])
            ])));

        Assert.Contains("audio/midi", exception.Message, StringComparison.Ordinal);
        Assert.Null(handler.Body);
    }

    [Fact]
    public void Capabilities_DeclareImageAudioVideoAndFileInput()
    {
        using var http = new HttpClient(new RecordingHandler(JsonResponse.Create("{}")));
        using var provider = new GeminiMultimodalProvider(
            new GeminiOptions("test-key", "gemini-4-hydrogen"), http);

        var modalities = provider.Capabilities.Inputs.Select(static input => input.Modality).ToArray();
        Assert.Contains(ContentModality.Audio, modalities);
        Assert.Contains(ContentModality.Video, modalities);
        Assert.Contains(ContentModality.File, modalities);
    }

    [Fact]
    public async Task CompleteAsync_AcceptsGoogleStorageUrisAndRejectsOtherSchemes()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"candidates":[{"content":{"parts":[{"text":"done"}]},"finishReason":"STOP"}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new GeminiMultimodalProvider(
            new GeminiOptions("test-key", "gemini-4-hydrogen"), http);

        MultimodalChatRequest Request(string uri) => new(
        [
            new MultimodalMessage(MultimodalChatRole.User,
            [
                new FileContent(new FileMedia(
                    new UriMediaSource(new Uri(uri)), new MediaMimeType("application/pdf")))
            ])
        ]);

        await provider.CompleteAsync(Request("gs://bucket/a.pdf"));
        Assert.Contains("\"fileUri\":\"gs://bucket/a.pdf\"", handler.Body, StringComparison.Ordinal);

        var rejected = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(Request("file:///etc/passwd")));
        Assert.Contains("HTTP, HTTPS, or gs://", rejected.Message, StringComparison.Ordinal);
    }
}
