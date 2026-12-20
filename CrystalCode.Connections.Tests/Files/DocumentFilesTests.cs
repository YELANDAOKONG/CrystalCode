using System.Net;
using System.Text;
using System.Text.Json;

using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

using CrystalCode.Connections.Anthropic;
using CrystalCode.Connections.Files;
using CrystalCode.Connections.Responses;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Sessions;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Anthropic;
using CrystalCode.Providers.Responses;

using Xunit;

namespace CrystalCode.Connections.Tests.Files;

public sealed class DocumentFilesTests
{
    private const string Key = "test-key";
    private const string Messages = """{"content":[{"type":"text","text":"done"}],"stop_reason":"end_turn"}""";
    private const string Responses = """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"done"}]}]}""";

    [Fact]
    public void ReuseScope_SeparatesAuthorizationMimeTypeAndRetention()
    {
        FileReferenceScope Scope(string project = "a", string mime = "text/plain", int hours = 24)
        {
            var provider = new ProviderDefinition(new ProviderName("test"), ProviderProtocol.Responses,
                new Uri("https://api.openai.com/v1/"), new Dictionary<string, ModelSettings> { ["model"] = new(8192) },
                filesApi: true, fileExpiryHours: hours);
            var policy = FileReusePolicy.Create(provider, Key,
                new Dictionary<string, string> { ["OpenAI-Project"] = project });
            return Assert.IsType<FileReusePolicy>(policy).Scope(mime);
        }

        var original = Scope();
        Assert.Equal(original.AuthorizationScope, Scope().AuthorizationScope);
        Assert.NotEqual(original.AuthorizationScope, Scope(project: "b").AuthorizationScope);
        Assert.False(original.UploadProfile.SequenceEqual(Scope(mime: "application/pdf").UploadProfile));
        Assert.False(original.UploadProfile.SequenceEqual(Scope(hours: 6).UploadProfile));
        Assert.Throws<ArgumentException>(() => Scope(hours: 721));
        Assert.Throws<ArgumentException>(() => Scope(hours: 0));
    }

    [Theory]
    [InlineData(true, "application/pdf")]
    [InlineData(false, "text/plain")]
    public async Task Complete_LargeDocumentUsesTheProviderFileIdAndCleansUp(bool anthropic, string mime)
    {
        var id = anthropic ? "file_document" : "file-document";
        var observed = new List<string>();
        var activity = new List<bool>();
        using var transport = new HttpClient(new TestTransport(async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            observed.Add(request.Method + " " + path);
            if (path == "/v1/files")
            {
                Assert.Equal(anthropic ? "api.anthropic.com" : "api.openai.com", request.RequestUri.Host);
                if (anthropic)
                {
                    Assert.Equal(Key, request.Headers.GetValues("x-api-key").Single());
                    Assert.Equal("2023-06-01", request.Headers.GetValues("anthropic-version").Single());
                }
                else
                {
                    Assert.Equal(Key, request.Headers.Authorization?.Parameter);
                    Assert.Equal("project", request.Headers.GetValues("OpenAI-Project").Single());
                }

                Assert.False(request.Headers.Contains("x-chat-only"));
                var form = Assert.IsType<MultipartFormDataContent>(request.Content);
                var metadata = form.ToDictionary(part => part.Headers.ContentDisposition!.Name!.Trim('"'));
                Assert.Equal(mime, metadata["file"].Headers.ContentType!.MediaType);
                Assert.Equal(21 * 1024 * 1024, metadata["file"].Headers.ContentLength);
                Assert.Equal("3600", await metadata[anthropic ? "expires_in_seconds" : "expires_after[seconds]"].ReadAsStringAsync(token));
                if (!anthropic)
                {
                    Assert.Equal("user_data", await metadata["purpose"].ReadAsStringAsync(token));
                }

                Assert.Equal(new[] { true }, activity);
                return Json($$"""{"id":"{{id}}"}""");
            }

            if (request.Method == HttpMethod.Delete)
            {
                return Json("{}");
            }

            Assert.Equal(new[] { true, false }, activity);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStreamAsync(token));
            var blocks = body.RootElement.GetProperty(anthropic ? "messages" : "input")[0].GetProperty("content");
            Assert.Equal("before", blocks[0].GetProperty("text").GetString());
            Assert.Equal(id, (anthropic ? blocks[1].GetProperty("source") : blocks[1]).GetProperty("file_id").GetString());
            Assert.Equal("after", blocks[2].GetProperty("text").GetString());
            return Json(anthropic ? Messages : Responses);
        }));
        using var client = CreateClient(anthropic, transport, activity.Add);

        var result = await client.CompleteAsync(Request(Document(21 * 1024 * 1024, mime)));

        Assert.NotEmpty(result.Candidates);
        Assert.Equal(new[] { "POST /v1/files", anthropic ? "POST /v1/messages" : "POST /v1/responses", $"DELETE /v1/files/{id}" }, observed);
    }

    [Fact]
    public async Task Stream_UsesHostedDocumentWhenInlineBudgetIsExceeded()
    {
        var requests = new List<string>();
        using var transport = new HttpClient(new TestTransport(async (request, token) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            requests.Add(request.Method + " " + path);
            if (path == "/v1/files")
            {
                return Json("""{"id":"file_document"}""");
            }

            if (request.Method == HttpMethod.Delete)
            {
                return Json("{}");
            }

            using var body = JsonDocument.Parse(await request.Content!.ReadAsStreamAsync(token));
            var block = body.RootElement.GetProperty("messages")[0].GetProperty("content")[1];
            Assert.Equal("file_document", block.GetProperty("source").GetProperty("file_id").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    data: {"type":"message_start","message":{"content":[],"usage":{"input_tokens":8,"output_tokens":1}}}

                    data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

                    data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"done"}}

                    data: {"type":"content_block_stop","index":0}

                    data: {"type":"message_delta","delta":{"stop_reason":"end_turn"}}

                    data: {"type":"message_stop"}


                    """, Encoding.UTF8, "text/event-stream")
            };
        }));
        using var client = CreateClient(true, transport, measure: (request, _) => request.Items.OfType<MultimodalMessage>()
            .SelectMany(message => message.Contents).OfType<FileContent>().Any(file => file.File.Source is InlineMediaSource)
                ? 2 : 1);
        var events = new List<MultimodalChatStreamEvent>();
        await foreach (var item in client.StreamAsync(Request(Document(64, "application/pdf"))))
        {
            events.Add(item);
        }

        Assert.Contains(events, item => item is MultimodalMessageTextDelta { Text: "done" });
        Assert.Equal(new[] { "POST /v1/files", "POST /v1/messages", "DELETE /v1/files/file_document" }, requests);
    }

    [Fact]
    public async Task Stream_UploadFailureStopsInferenceAndOmitsResponseBody()
    {
        var calls = 0;
        using var transport = new HttpClient(new TestTransport((request, _) =>
        {
            calls++;
            Assert.Equal("/v1/files", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Json("""{"error":{"message":"untrusted upload details"}}""", HttpStatusCode.TooManyRequests));
        }));
        using var client = CreateClient(false, transport);
        await using var stream = client.StreamAsync(Request(Document(21 * 1024 * 1024, "text/plain"))).GetAsyncEnumerator();

        var error = await Assert.ThrowsAsync<FileAttachmentPreparationException>(() => stream.MoveNextAsync().AsTask());
        Assert.Contains("quota or rate limit", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("untrusted", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Stream_RejectsResponsesCombinedLimitBeforeContactingTheProvider()
    {
        using var transport = new HttpClient(new TestTransport((_, _) => throw new InvalidOperationException("Unexpected HTTP request.")));
        using var client = CreateClient(false, transport);
        var document = Document(26_000_000, "application/pdf");
        var request = new MultimodalChatRequest([new MultimodalMessage(MultimodalChatRole.User, [document, document])]);
        await using var stream = client.StreamAsync(request).GetAsyncEnumerator();

        var error = await Assert.ThrowsAsync<FilesApiException>(() => stream.MoveNextAsync().AsTask());
        Assert.Equal(413, error.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "{}")]
    [InlineData(HttpStatusCode.OK, """{"id":"file_document1","expires_at":"2000-01-01T00:00:00Z"}""")]
    public async Task Complete_ConfirmsMissingOrExpiredFileBeforeReplayAndDeletesBothAttempts(
        HttpStatusCode metadataStatus, string metadata)
    {
        var uploads = 0;
        var sends = 0;
        var deleted = new List<string>();
        using var transport = new HttpClient(new TestTransport((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/files")
            {
                return Task.FromResult(Json($$"""{"id":"file_document{{++uploads}}"}"""));
            }

            if (request.Method == HttpMethod.Get)
            {
                Assert.EndsWith("file_document1", path, StringComparison.Ordinal);
                return Task.FromResult(Json(metadata, metadataStatus));
            }

            if (request.Method == HttpMethod.Delete)
            {
                deleted.Add(path);
                return Task.FromResult(Json("{}"));
            }

            return Task.FromResult(++sends == 1 ? Json("{}", HttpStatusCode.BadRequest) : Json(Messages));
        }));
        using var client = CreateClient(true, transport);

        var result = await client.CompleteAsync(Request(Document(21 * 1024 * 1024, "application/pdf")));

        Assert.NotEmpty(result.Candidates);
        Assert.Equal(2, uploads);
        Assert.Equal(2, sends);
        Assert.Equal(new[] { "/v1/files/file_document1", "/v1/files/file_document2" }, deleted);
    }

    [Fact]
    public async Task Stream_RecognizesTransientInferenceTransportFailureAfterUpload()
    {
        var transportFailure = new HttpRequestException("The connection closed before a response.");
        var deleted = new List<string>();
        using var transport = new HttpClient(new TestTransport((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/files")
            {
                return Task.FromResult(Json("""{"id":"file-document"}"""));
            }

            if (request.Method == HttpMethod.Delete)
            {
                deleted.Add(path);
                return Task.FromResult(Json("{}"));
            }

            Assert.Equal("/v1/responses", path);
            return Task.FromException<HttpResponseMessage>(transportFailure);
        }));
        using var client = CreateClient(false, transport);
        await using var stream = client.StreamAsync(Request(Document(21 * 1024 * 1024, "text/plain"))).GetAsyncEnumerator();

        var error = await Assert.ThrowsAsync<FilesApiException>(() => stream.MoveNextAsync().AsTask());

        Assert.Same(transportFailure, error.InnerException);
        Assert.True(SessionRetry.TryDescribe(error, out _));
        Assert.Equal(new[] { "/v1/files/file-document" }, deleted);
    }

    [Fact]
    public async Task Complete_PreservesContextErrorWhenMetadataCannotConfirmAMissingFile()
    {
        using var transport = new HttpClient(new TestTransport((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/files")
            {
                return Task.FromResult(Json("""{"id":"file_document"}"""));
            }

            if (request.Method == HttpMethod.Get)
            {
                return Task.FromResult(Json("""{"id":"file_document","expires_at":"invalid"}"""));
            }

            if (request.Method == HttpMethod.Delete)
            {
                return Task.FromResult(Json("{}"));
            }

            Assert.Equal("/v1/messages", path);
            return Task.FromResult(Json("""{"error":{"code":"context_length_exceeded","message":"Echoed file_document"}}""",
                HttpStatusCode.BadRequest));
        }));
        using var client = CreateClient(true, transport);

        var error = await Assert.ThrowsAsync<FilesApiException>(() =>
            client.CompleteAsync(Request(Document(21 * 1024 * 1024, "application/pdf"))));

        var details = SessionRetry.DescribeFailure(error);
        Assert.Equal("The model request exceeded the context window.", details.Summary);
        Assert.Equal("context_length_exceeded", error.ErrorCode);
        Assert.DoesNotContain("file_document", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Factory_AdvertisesDocumentUploadOnlyWhenOptedIn(bool anthropic)
    {
        IChatClientFactory factory = anthropic ? new AnthropicClientFactory() : new ResponsesClientFactory();
        var protocol = anthropic ? ProviderProtocol.Anthropic : ProviderProtocol.Responses;
        var endpoint = new Uri(anthropic ? "https://api.anthropic.com/v1/" : "https://api.openai.com/v1/");
        var name = new ProviderName(anthropic ? "anthropic" : "openai");
        foreach (var enabled in new[] { false, true })
        {
            var provider = new ProviderDefinition(name, protocol, endpoint,
                new Dictionary<string, ModelSettings> { ["model"] = new(8192, fileInput: true) }, filesApi: enabled);
            var settings = new HarnessSettings(name, "model", ApprovalMode.Default, 0.8, new ProviderCatalog([provider]));
            var client = factory.CreateMultimodal(settings, new ProviderCredential(Key),
                () => new ProviderRequestContext("test", null, _ => { }), new MultimodalFileRequests(Path.GetTempPath()));
            using var lifetime = Assert.IsAssignableFrom<IDisposable>(client);
            Assert.Equal(enabled, client is IMultimodalFileUploadClient);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Complete_ReusesAcrossClientsAndRepairsMissingReference(bool anthropic)
    {
        var home = Directory.CreateTempSubdirectory();
        var uploads = 0;
        var calls = 0;
        var deletes = 0;
        var prefix = anthropic ? "file_" : "file-";
        var document = Request(Document(21 * 1024 * 1024, "application/pdf"));
        try
        {
            for (var round = 0; round < 4; round++)
            {
                using var transport = new HttpClient(new TestTransport(async (request, token) =>
                {
                    if (request.Method == HttpMethod.Delete)
                    {
                        deletes++;
                        return Json("{}");
                    }

                    if (request.Method == HttpMethod.Get)
                    {
                        return Json("{}", HttpStatusCode.NotFound);
                    }

                    if (request.RequestUri!.AbsolutePath == "/v1/files")
                    {
                        var form = Assert.IsType<MultipartFormDataContent>(request.Content);
                        var expiry = form.Single(part => part.Headers.ContentDisposition!.Name!.Contains("seconds", StringComparison.Ordinal));
                        Assert.Equal("86400", await expiry.ReadAsStringAsync(token));
                        var id = prefix + ++uploads;
                        return Json(anthropic
                            ? $$"""{"id":"{{id}}","expires_at":"2099-01-01T00:00:00Z"}"""
                            : $$"""{"id":"{{id}}","expires_at":4070908800}""");
                    }

                    var body = await request.Content!.ReadAsStringAsync(token);
                    Assert.Contains(prefix + uploads, body, StringComparison.Ordinal);
                    return ++calls == 2 ? Json("{}", HttpStatusCode.BadRequest) : Json(anthropic ? Messages : Responses);
                }));
                using var client = CreateClient(anthropic, transport, home: home.FullName, key: round == 3 ? "rotated" : Key);
                await client.CompleteAsync(document);
            }

            Assert.Equal(3, uploads);
            Assert.Equal(5, calls);
            Assert.Equal(0, deletes);
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true, "image/png", "image")]
    [InlineData(false, "image/png", "input_image")]
    [InlineData(false, "audio/wav", "input_audio")]
    [InlineData(false, "video/mp4", "input_video_reference")]
    public async Task Complete_EncodesHostedMedia(bool anthropic, string mime, string type)
    {
        var id = anthropic ? "file_uploaded" : "file-uploaded";
        var uploads = 0;
        using var transport = new HttpClient(new TestTransport(async (request, token) =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                return Json("{}");
            }

            if (request.RequestUri!.AbsolutePath == "/v1/files")
            {
                uploads++;
                var form = Assert.IsType<MultipartFormDataContent>(request.Content);
                Assert.Equal(mime, form.First().Headers.ContentType!.MediaType);
                if (!anthropic)
                {
                    Assert.Equal(type == "input_image" ? "vision" : "user_data", await form.ElementAt(1).ReadAsStringAsync(token));
                }

                return Json($$"""{"id":"{{id}}"}""");
            }

            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var part = json.RootElement.GetProperty(anthropic ? "messages" : "input")[0].GetProperty("content")[1];
            Assert.Equal(type, part.GetProperty("type").GetString());
            Assert.Equal(id, (anthropic ? part.GetProperty("source") : part).GetProperty("file_id").GetString());
            if (type == "input_video_reference")
            {
                Assert.Equal("server", part.GetProperty("execution").GetString());
                Assert.Equal("video_read", json.RootElement.GetProperty("tools")[0].GetProperty("type").GetString());
            }

            return Json(anthropic ? Messages : Responses);
        }));
        using var client = CreateClient(anthropic, transport, media: true);
        var source = new InlineMediaSource(new byte[256 * 1024]);
        var format = new MediaMimeType(mime);
        MultimodalContent part = mime switch
        {
            "video/mp4" => new VideoContent(new VideoMedia(source, format)),
            "audio/wav" => new AudioContent(new AudioMedia(source, format)),
            _ => new ImageContent(new ImageMedia(source, format))
        };
        await client.CompleteAsync(Request(part));
        Assert.Equal(1, uploads);
    }

    private static DocumentFilesClient CreateClient(bool anthropic, HttpClient transport, Action<bool>? report = null,
        Func<MultimodalChatRequest, bool, int>? measure = null, string? home = null, string key = Key, bool media = false)
    {
        var endpoint = new Uri(anthropic ? "https://api.anthropic.com/v1/" : "https://api.openai.com/v1/");
        var headers = new Dictionary<string, string> { ["OpenAI-Project"] = "project", ["x-chat-only"] = "test" };
        var provider = new ProviderDefinition(new ProviderName("test"),
            anthropic ? ProviderProtocol.Anthropic : ProviderProtocol.Responses, endpoint,
            new Dictionary<string, ModelSettings> { ["model"] = new(8192) }, filesApi: true, fileReuse: home is not null);
        ProviderRequestContext Context() => new("test", null, _ => { })
        {
            ReportAttachmentUpload = report,
            NativeTools = media && !anthropic
                ? JsonSerializer.SerializeToElement(new[] { new { type = "video_read", execution = "server" } })
                : null
        };
        IStreamingMultimodalChatClient model = anthropic
            ? new AnthropicMultimodalProvider(new AnthropicOptions(key, "model", endpoint), transport)
            : new ResponsesMultimodalProvider(new ResponsesOptions(key, "model", endpoint,
                requestShape: new ResponsesRequestShape { AudioInput = media, HostedVideoInput = media })
                { RequestContext = Context }, transport);
        return new DocumentFilesClient(model,
            new MultipartFilesClient(transport, anthropic ? ProviderProtocol.Anthropic : ProviderProtocol.Responses,
                key, TimeSpan.FromSeconds(10), headers, FileReusePolicy.Create(provider, key, headers), FileUploadPolicy.From(provider)),
            new MultimodalFileRequests(home ?? Path.GetTempPath()),
            Context,
            anthropic ? 100_000_000 : 49_999_999, anthropic ? null : 50_000_000, measure, measure is null ? null : 1);
    }

    private static FileContent Document(int size, string mime) =>
        new(new FileMedia(new InlineMediaSource(new byte[size]), new MediaMimeType(mime)));

    private static MultimodalChatRequest Request(MultimodalContent file) =>
        new([new MultimodalMessage(MultimodalChatRole.User, [new TextContent("before"), file, new TextContent("after")])]);

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class TestTransport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
