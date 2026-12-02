using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using CrystalCode.Providers.Anthropic;

using Xunit;

namespace CrystalCode.Providers.Tests.Anthropic;

public sealed class AnthropicMultimodalProviderTests
{
    [Fact]
    public async Task CompleteAsync_WritesUserAndToolResultImages()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """
            {"content":[{"type":"text","text":"done"}],"stop_reason":"end_turn"}
            """));
        using var http = new HttpClient(handler);
        using var provider = new AnthropicMultimodalProvider(
            new AnthropicOptions(
                "test-key",
                "claude-test",
                new Uri("https://example.test/v1/")),
            http);

        var response = await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(
                MultimodalChatRole.User,
                [new TextContent("inspect "), InlineImage([1, 2, 3])]),
            JsonMultimodalToolCall("toolu_1", "render", "{}"),
            new MultimodalToolResult(
                "toolu_1",
                [
                    new TextContent("rendered"),
                    new ImageContent(new ImageMedia(
                        new UriMediaSource(new Uri("https://example.test/result.webp")),
                        new MediaMimeType("image/webp")))
                ])
        ]));

        Assert.Contains("\"type\":\"base64\"", handler.Body, StringComparison.Ordinal);
        Assert.Contains("\"media_type\":\"image/png\"", handler.Body, StringComparison.Ordinal);
        Assert.Contains("\"data\":\"AQID\"", handler.Body, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"url\"", handler.Body, StringComparison.Ordinal);
        Assert.Contains("https://example.test/result.webp", handler.Body, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"tool_result\"", handler.Body, StringComparison.Ordinal);
        Assert.Contains(
            "\"is_error\":false,\"cache_control\":{\"type\":\"ephemeral\"}",
            handler.Body,
            StringComparison.Ordinal);
        var message = Assert.IsType<MultimodalMessage>(response.Candidates[0].Items[0]);
        Assert.Equal("done", Assert.IsType<TextContent>(message.Contents[0]).Text);
    }

    [Fact]
    public async Task CompleteAsync_KeepsConversationBreakpointAfterImageExpansion()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """
            {"content":[{"type":"text","text":"done"}],"stop_reason":"end_turn"}
            """));
        using var http = new HttpClient(handler);
        using var provider = new AnthropicMultimodalProvider(
            new AnthropicOptions(
                "test-key",
                "claude-test",
                new Uri("https://example.test/v1/")),
            http);

        await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(
                MultimodalChatRole.User,
                [new TextContent("inspect "), InlineImage([1, 2, 3])])
        ]));

        Assert.Contains(
            "{\"type\":\"image\",\"source\":{\"type\":\"base64\",\"media_type\":\"image/png\",\"data\":\"AQID\"},\"cache_control\":{\"type\":\"ephemeral\"}}",
            handler.Body,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_RejectsAssistantImageBeforeRequest()
    {
        using var provider = new AnthropicMultimodalProvider(
            new AnthropicOptions(
                "test-key",
                "claude-test",
                new Uri("https://example.test/v1/")),
            new HttpClient());

        await Assert.ThrowsAsync<NotSupportedException>(() => provider.CompleteAsync(
            new MultimodalChatRequest(
            [
                new MultimodalMessage(
                    MultimodalChatRole.Assistant,
                    [InlineImage([1, 2, 3])])
            ])));
    }

    [Fact]
    public async Task CompleteAsync_RejectsJsonOutput()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = new AnthropicMultimodalProvider(
            new AnthropicOptions(
                "test-key",
                "claude-test",
                new Uri("https://example.test/v1/")),
            http);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new MultimodalChatRequest(
                [new MultimodalMessage(MultimodalChatRole.User, [new TextContent("json")])],
                jsonOutput: JsonResponse.OutputSchema())));

        Assert.Contains("does not support a JSON output schema", exception.Message, StringComparison.Ordinal);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task StreamAsync_ThrowsJsonErrorBody()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"type":"error","error":{"type":"invalid_request_error","message":"too many images"}}"""));
        using var http = new HttpClient(handler);
        using var provider = new AnthropicMultimodalProvider(
            new AnthropicOptions("test-key", "claude-test", new Uri("https://example.test/v1/")),
            http);

        var exception = await Assert.ThrowsAsync<AnthropicException>(async () =>
        {
            await foreach (var item in provider.StreamAsync(new MultimodalChatRequest(
            [
                new MultimodalMessage(MultimodalChatRole.User, [new TextContent("Hi")])
            ])))
            {
                _ = item;
            }
        });

        Assert.Equal("invalid_request_error", exception.ErrorCode);
        Assert.Contains("too many images", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ended before", exception.Message, StringComparison.Ordinal);
    }

    private static ImageContent InlineImage(byte[] data) =>
        new(new ImageMedia(
            new InlineMediaSource(data),
            new MediaMimeType("image/png")));

    [Fact]
    public async Task CompleteAsync_WritesPdfAndTextDocumentBlocks()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"content":[{"type":"text","text":"done"}],"stop_reason":"end_turn"}"""));
        using var http = new HttpClient(handler);
        using var provider = new AnthropicMultimodalProvider(
            new AnthropicOptions("test-key", "claude-test", new Uri("https://example.test/v1/")), http);

        await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User,
            [
                new TextContent("read "),
                new FileContent(new FileMedia(
                    new InlineMediaSource(new byte[] { 1, 2, 3 }), new MediaMimeType("application/pdf"), "a.pdf")),
                new FileContent(new FileMedia(
                    new UriMediaSource(new Uri("https://example.test/b.pdf")), new MediaMimeType("application/pdf"))),
                new FileContent(new FileMedia(
                    new InlineMediaSource("hello"u8.ToArray()), new MediaMimeType("text/plain")))
            ])
        ]));

        using var document = System.Text.Json.JsonDocument.Parse(handler.Body!);
        var content = document.RootElement.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal("document", content[1].GetProperty("type").GetString());
        Assert.Equal("base64", content[1].GetProperty("source").GetProperty("type").GetString());
        Assert.Equal("AQID", content[1].GetProperty("source").GetProperty("data").GetString());
        Assert.Equal("a.pdf", content[1].GetProperty("title").GetString());
        Assert.Equal("url", content[2].GetProperty("source").GetProperty("type").GetString());
        Assert.Equal("text", content[3].GetProperty("source").GetProperty("type").GetString());
        Assert.Equal("hello", content[3].GetProperty("source").GetProperty("data").GetString());
    }

    [Theory]
    [InlineData("image", "image/bmp")]
    [InlineData("file", "application/zip")]
    public async Task CompleteAsync_RejectsATypeAnthropicDoesNotList(string kind, string mimeType)
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = new AnthropicMultimodalProvider(
            new AnthropicOptions("test-key", "claude-test", new Uri("https://api.anthropic.com/v1/")), http);
        MultimodalContent content = kind == "image"
            ? new ImageContent(new ImageMedia(new InlineMediaSource(new byte[] { 1 }), new MediaMimeType(mimeType)))
            : new FileContent(new FileMedia(new InlineMediaSource(new byte[] { 1 }), new MediaMimeType(mimeType)));

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new MultimodalChatRequest(
                [new MultimodalMessage(MultimodalChatRole.User, [content])])));

        Assert.Contains(mimeType, exception.Message, StringComparison.Ordinal);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task CompleteAsync_PassesAnyImageTypeThroughAGateway()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"content":[{"type":"text","text":"done"}],"stop_reason":"end_turn"}"""));
        using var http = new HttpClient(handler);
        using var provider = new AnthropicMultimodalProvider(
            new AnthropicOptions("test-key", "claude-test", new Uri("https://gateway.example/v1/")), http);

        await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User,
            [
                new ImageContent(new ImageMedia(
                    new InlineMediaSource(new byte[] { 1 }), new MediaMimeType("image/heic")))
            ])
        ]));

        Assert.Contains("\"media_type\":\"image/heic\"", handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_RejectsATextDocumentThatIsNotUtf8AsUnsupportedInput()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = new AnthropicMultimodalProvider(
            new AnthropicOptions("test-key", "claude-test", new Uri("https://example.test/v1/")), http);

        await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new MultimodalChatRequest(
            [
                new MultimodalMessage(MultimodalChatRole.User,
                [
                    new FileContent(new FileMedia(
                        new InlineMediaSource(new byte[] { 0xFF, 0xFE }), new MediaMimeType("text/plain")))
                ])
            ])));

        Assert.Null(handler.Body);
    }
}
