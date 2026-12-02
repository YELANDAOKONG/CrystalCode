using System.Text;

using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Responses;

using Xunit;

namespace CrystalCode.Providers.Tests.Responses;

public sealed class ResponsesMultimodalProviderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stream_ThrowsJsonErrorBodyAndReportsItsUsage(bool buffered)
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"error":{"code":"server_error","message":"failed"},"usage":{"output_tokens":3}}"""));
        using var http = new HttpClient(handler);
        var usage = new List<ProviderRequestUsage>();
        using var provider = new ResponsesMultimodalProvider(
            new ResponsesOptions("test-key", "gpt-test", new Uri("https://example.test/v1/"),
                requestShape: new ResponsesRequestShape(CompleteOverStream: buffered))
            {
                RequestContext = () => new("main", null, usage.Add)
            },
            http);
        var request = new MultimodalChatRequest(
            [new MultimodalMessage(MultimodalChatRole.User, [new TextContent("Hi")])]);

        var error = await Assert.ThrowsAsync<ResponsesException>(async () =>
        {
            if (buffered)
            {
                await provider.CompleteAsync(request);
                return;
            }

            await foreach (var _ in provider.StreamAsync(request))
            {
            }
        });

        Assert.Equal("server_error", error.ErrorCode);
        Assert.Equal(new ProviderRequestUsage(1, OutputTokens: 3), Assert.Single(usage));
    }

    [Fact]
    public async Task CompleteAsync_WritesInlineAndUriImages()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"done"}]}]}"""));
        using var http = new HttpClient(handler);
        using var provider = CreateProvider(http);
        var request = new MultimodalChatRequest(
        [
            new MultimodalMessage(
                MultimodalChatRole.User,
                [
                    new TextContent("Inspect these images"),
                    Image([1, 2, 3], "image/png"),
                    Image(new Uri("https://example.test/image.webp"), "image/webp")
                ])
        ]);

        var response = await provider.CompleteAsync(request);

        Assert.Contains(
            "\"image_url\":\"data:image/png;base64,AQID\"",
            handler.Body,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"image_url\":\"https://example.test/image.webp\"",
            handler.Body,
            StringComparison.Ordinal);
        var message = Assert.IsType<MultimodalMessage>(response.Candidates[0].Items[0]);
        Assert.Equal("done", Assert.IsType<TextContent>(message.Contents[0]).Text);
    }

    [Fact]
    public async Task CompleteAsync_WritesImageToolResultAsTypedOutput()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"done"}]}]}"""));
        using var http = new HttpClient(handler);
        using var provider = CreateProvider(http);
        var request = new MultimodalChatRequest(
        [
            new MultimodalMessage(
                MultimodalChatRole.User,
                [new TextContent("Inspect the tool output")]),
            JsonMultimodalToolCall("call_1", "render", "{}"),
            new MultimodalToolResult(
                "call_1",
                [new TextContent("rendered"), Image([4, 5, 6], "image/png")])
        ]);

        await provider.CompleteAsync(request);

        Assert.Contains(
            "\"type\":\"function_call_output\"",
            handler.Body,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"type\":\"input_image\"",
            handler.Body,
            StringComparison.Ordinal);
        Assert.Contains(
            "data:image/png;base64,BAUG",
            handler.Body,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task StreamAsync_MapsTypedTextToolUsageAndCompletion()
    {
        var handler = new RecordingHandler(JsonResponse.CreateStream(
            """
            data: {"type":"response.output_text.delta","output_index":0,"delta":"hello"}

            data: {"type":"response.output_item.added","output_index":1,"item":{"type":"function_call","call_id":"call_1","name":"read","arguments":""}}

            data: {"type":"response.function_call_arguments.delta","output_index":1,"delta":"{}"}

            data: {"type":"response.completed","response":{"status":"completed","usage":{"input_tokens":4,"output_tokens":2}}}

            """));
        using var http = new HttpClient(handler);
        using var provider = CreateProvider(http);
        var events = new List<MultimodalChatStreamEvent>();

        await foreach (var streamEvent in provider.StreamAsync(
            new MultimodalChatRequest(
            [
                new MultimodalMessage(
                    MultimodalChatRole.User,
                    [new TextContent("Hi")])
            ])))
        {
            events.Add(streamEvent);
        }

        Assert.Contains(events, item => item is MultimodalMessageStarted);
        Assert.Contains(
            events,
            item => item is MultimodalMessageTextDelta { Text: "hello" });
        Assert.Contains(
            events,
            item => item is MultimodalToolCallDelta
            {
                CallIdDelta: "call_1",
                NameDelta: "read"
            });
        Assert.Contains(events, item => item is MultimodalChatUsageReceived);
        Assert.Contains(
            events,
            item => item is MultimodalChatCandidateCompleted
            {
                FinishReason: var reason
            } && reason == FinishReason.ToolCalls);
    }

    [Fact]
    public void Capabilities_AdvertiseOnlyTextAndImageInput()
    {
        using var provider = CreateProvider(new HttpClient());

        Assert.Contains(
            provider.Capabilities.Inputs,
            item => item.Modality == ContentModality.Text);
        var image = Assert.Single(
            provider.Capabilities.Inputs,
            item => item.Modality == ContentModality.Image);
        Assert.Contains(MediaSourceKind.Inline, image.SourceKinds);
        Assert.Contains(MediaSourceKind.Uri, image.SourceKinds);
        Assert.Single(provider.Capabilities.Outputs);
        Assert.Equal(ContentModality.Text, provider.Capabilities.Outputs[0].Modality);
    }

    [Fact]
    public async Task CompleteAsync_ReplaysForeignReasoningAsText()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"done"}]}]}"""));
        using var http = new HttpClient(handler);
        using var provider = CreateProvider(http);
        var request = new MultimodalChatRequest(
        [
            new MultimodalMessage(
                MultimodalChatRole.User,
                [new TextContent("Hi")]),
            new MultimodalReasoningItem(
                new MultimodalReasoningContent(
                    [
                        new MultimodalReasoningPart(
                            new TextContent("thought"),
                            MultimodalReasoningKind.Trace)
                    ],
                    new OpaqueReasoningState(
                        "anthropic.messages.thinking",
                        Encoding.UTF8.GetBytes(
                            """{"type":"thinking","thinking":"thought","signature":"sig"}""")))),
            new MultimodalMessage(
                MultimodalChatRole.Assistant,
                [new TextContent("answer")])
        ]);

        await provider.CompleteAsync(request);

        Assert.Contains(
            "\"type\":\"message\",\"role\":\"assistant\",\"content\":\"thought\"",
            handler.Body,
            StringComparison.Ordinal);
        Assert.DoesNotContain("signature", handler.Body, StringComparison.Ordinal);
    }

    private static ResponsesMultimodalProvider CreateProvider(HttpClient http) =>
        new(
            new ResponsesOptions(
                "test-key",
                "gpt-test",
                new Uri("https://example.test/v1/")),
            http);

    private static ImageContent Image(byte[] data, string mimeType) =>
        new(new ImageMedia(
            new InlineMediaSource(data),
            new MediaMimeType(mimeType)));

    private static ImageContent Image(Uri uri, string mimeType) =>
        new(new ImageMedia(
            new UriMediaSource(uri),
            new MediaMimeType(mimeType)));

    [Fact]
    public async Task CompleteAsync_RejectsJsonOutput()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = CreateProvider(http);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new MultimodalChatRequest(
                [new MultimodalMessage(MultimodalChatRole.User, [new TextContent("json")])],
                jsonOutput: JsonResponse.OutputSchema())));

        Assert.Contains("does not support a JSON output schema", exception.Message, StringComparison.Ordinal);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task CompleteAsync_WritesInputFileForUserAndToolResult()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"done"}]}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new ResponsesMultimodalProvider(
            new ResponsesOptions("test-key", "gpt-test", new Uri("https://example.test/v1/")), http);

        await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User,
            [
                new TextContent("read"),
                new FileContent(new FileMedia(
                    new InlineMediaSource(new byte[] { 1, 2, 3 }), new MediaMimeType("application/pdf"), "a.pdf")),
                new FileContent(new FileMedia(
                    new UriMediaSource(new Uri("https://example.test/b.pdf")), new MediaMimeType("application/pdf")))
            ])
        ]));

        using var document = System.Text.Json.JsonDocument.Parse(handler.Body!);
        var content = document.RootElement.GetProperty("input")[0].GetProperty("content");
        Assert.Equal("input_file", content[1].GetProperty("type").GetString());
        Assert.Equal("a.pdf", content[1].GetProperty("filename").GetString());
        Assert.Equal("data:application/pdf;base64,AQID", content[1].GetProperty("file_data").GetString());
        Assert.Equal("https://example.test/b.pdf", content[2].GetProperty("file_url").GetString());
    }

    [Fact]
    public async Task CompleteAsync_RejectsAnImageTypeOpenAIDoesNotList()
    {
        var handler = new RecordingHandler(JsonResponse.Create("{}"));
        using var http = new HttpClient(handler);
        using var provider = new ResponsesMultimodalProvider(
            new ResponsesOptions("test-key", "gpt-test", new Uri("https://api.openai.com/v1/")), http);

        var exception = await Assert.ThrowsAsync<NotSupportedException>(
            () => provider.CompleteAsync(new MultimodalChatRequest(
            [
                new MultimodalMessage(MultimodalChatRole.User,
                [
                    new ImageContent(new ImageMedia(
                        new InlineMediaSource(new byte[] { 1 }), new MediaMimeType("image/tiff")))
                ])
            ])));

        Assert.Contains("image/tiff", exception.Message, StringComparison.Ordinal);
        Assert.Null(handler.Body);
    }

    [Fact]
    public async Task CompleteAsync_PassesAnyImageTypeThroughAGateway()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new ResponsesMultimodalProvider(
            new ResponsesOptions("test-key", "gpt-test", new Uri("https://gateway.example/v1/")), http);

        await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User,
            [
                new ImageContent(new ImageMedia(
                    new InlineMediaSource(new byte[] { 1 }), new MediaMimeType("image/heic")))
            ])
        ]));

        Assert.Contains("data:image/heic;base64,", handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CompleteAsync_NamesAnUnnamedInlineFile()
    {
        var handler = new RecordingHandler(JsonResponse.Create(
            """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}"""));
        using var http = new HttpClient(handler);
        using var provider = new ResponsesMultimodalProvider(
            new ResponsesOptions("test-key", "gpt-test", new Uri("https://example.test/v1/")), http);

        await provider.CompleteAsync(new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User,
            [
                new FileContent(new FileMedia(
                    new InlineMediaSource(new byte[] { 1 }), new MediaMimeType("application/pdf")))
            ])
        ]));

        Assert.Contains("\"filename\":\"document.pdf\"", handler.Body, StringComparison.Ordinal);
    }
}
