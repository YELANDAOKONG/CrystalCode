using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Xunit;

using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Tools;

using CrystalCode.Connections.Gemini;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Plugins.Disk;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Resources;
using CrystalCode.Plugins.Clients;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Hooks.Interfaces;
using CrystalCode.Providers.Gemini;

namespace CrystalCode.Connections.Tests;

public sealed class GeminiFilesTests
{
    private const string Key = "test-key";
    // Below any real attachment, so the upload path runs for the tiny test attachment.
    private const int ForceUpload = 1;
    private const string Host = "https://generativelanguage.googleapis.com";
    private const string UploadPath = "/upload/v1beta/files";
    private const string UploadUri = Host + UploadPath + "?upload_id=private-upload-token";
    private const string FileUri = Host + "/v1beta/files/first-file";
    private const string Processing = """{"name":"files/first-file","state":"PROCESSING"}""";
    private const string Active = """{"name":"files/first-file","state":"ACTIVE","uri":"https://generativelanguage.googleapis.com/v1beta/files/first-file"}""";
    private const string Result = """{"candidates":[{"content":{"parts":[{"text":"done"}]},"finishReason":"STOP"}]}""";

    [Theory]
    [InlineData("always", 32, true)]
    [InlineData("auto", 262143, false)]
    [InlineData("auto", 262144, true)]
    [InlineData("largeOnly", 262144, false)]
    public async Task ImageUploadUsesConfiguredStrategy(string strategy, int length, bool uploaded)
    {
        using var home = new TemporaryDirectory();
        async Task<HttpResponseMessage> Infer(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadAsStringAsync(token);
            Assert.Contains(uploaded ? "fileData" : "inlineData", body, StringComparison.Ordinal);
            return Json(Result);
        }

        var transport = uploaded
            ? new ScriptedTransport((_, _) => Completed(UploadStarted()), (_, _) => Completed(Json(UploadFile(Active))), Infer, ExpectDelete())
            : new ScriptedTransport(Infer);
        var client = CreateClient(home.Root, transport, strategy: strategy);
        using var lifetime = (IDisposable)client;
        var image = new ImageContent(new ImageMedia(new InlineMediaSource(new byte[length]), new MediaMimeType("image/png")));
        await client.CompleteAsync(new MultimodalChatRequest([new MultimodalMessage(MultimodalChatRole.User, [image])]));
        Assert.Equal(0, transport.Pending);
    }

    [Theory]
    [InlineData(21 * 1024 * 1024, GeminiUploadMultimodalClient.DefaultInlineRequestLimit)]
    [InlineData(1024, 1000)]
    public async Task SessionStream_UploadsLargeOrOverBudgetHistoryAndReportsUploadActivity(int length, int limit)
    {
        using var home = new TemporaryDirectory();
        var bytes = new byte[length];
        "%PDF-1.7"u8.CopyTo(bytes);
        var activity = new List<bool>();
        var inference = new List<Uri>();
        var transport = new ScriptedTransport(
            (request, _) =>
            {
                Assert.Equal(new[] { true }, activity);
                Assert.Equal(UploadPath, request.RequestUri!.AbsolutePath);
                return Completed(UploadStarted());
            },
            async (request, token) =>
            {
                Assert.Equal(length, request.Content!.Headers.ContentLength);
                await using var body = await request.Content.ReadAsStreamAsync(token);
                Assert.Equal(SHA256.HashData(bytes), await SHA256.HashDataAsync(body, token));
                return Json(UploadFile(Active));
            },
            async (request, token) =>
            {
                Assert.Equal(new[] { true, false }, activity);
                Assert.EndsWith(":streamGenerateContent", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStreamAsync(token));
                var content = body.RootElement.GetProperty("contents");
                var parts = content[0].GetProperty("parts");
                Assert.Equal("before", parts[0].GetProperty("text").GetString());
                Assert.Equal(FileUri, parts[1].GetProperty("fileData").GetProperty("fileUri").GetString());
                Assert.Equal("after", parts[2].GetProperty("text").GetString());
                Assert.Equal("follow up", content[2].GetProperty("parts")[0].GetProperty("text").GetString());
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"data: {Result}\n\n", Encoding.UTF8, "text/event-stream")
                };
            },
            ExpectDelete());
        var client = CreateClient(home.Root, transport, limit, activity.Add, new InferenceProbe(inference));
        using var lifetime = (IDisposable)client;
        var file = new FileContent(new FileMedia(new InlineMediaSource(bytes), new MediaMimeType("application/pdf")));
        var request = new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User, [new TextContent("before"), file, new TextContent("after")]),
            new MultimodalMessage(MultimodalChatRole.Assistant, [new TextContent("previous answer")]),
            new MultimodalMessage(MultimodalChatRole.User, [new TextContent("follow up")])
        ]);
        var events = new List<MultimodalChatStreamEvent>();
        await foreach (var item in client.StreamAsync(request))
        {
            events.Add(item);
        }

        Assert.Contains(events, item => item is MultimodalMessageTextDelta { Text: "done" });
        Assert.EndsWith(":streamGenerateContent", Assert.Single(inference).AbsolutePath, StringComparison.Ordinal);
        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public async Task SessionStream_CleansUpEarlierUploadWhenAnotherFails()
    {
        using var home = new TemporaryDirectory();
        var activity = new List<bool>();
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Active))),
            (_, _) => Completed(Json("""{"error":{"message":"private provider detail"}}""", HttpStatusCode.TooManyRequests)),
            ExpectDelete());
        var client = CreateClient(home.Root, transport, 400, activity.Add);
        using var lifetime = (IDisposable)client;
        var first = new InlineMediaSource(new byte[1024]);
        var second = new InlineMediaSource(new byte[2048]);
        var request = new MultimodalChatRequest(
        [
            new MultimodalMessage(MultimodalChatRole.User,
                [new FileContent(new FileMedia(first, new MediaMimeType("application/pdf"))),
                 new FileContent(new FileMedia(second, new MediaMimeType("application/pdf")))])
        ]);
        await using var stream = client.StreamAsync(request).GetAsyncEnumerator();
        var failure = await Assert.ThrowsAsync<FileAttachmentPreparationException>(() => stream.MoveNextAsync().AsTask());
        Assert.Equal(1, failure.AttachmentIndex);
        Assert.Contains("quota or rate limit", failure.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { true, false, true, false }, activity);
        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public async Task DescribeDocument_UsesUploadWhenTheInlineRequestDoesNotFit()
    {
        using var home = new TemporaryDirectory();
        var path = Path.Combine(home.Root, "report.pdf");
        await File.WriteAllBytesAsync(path, "%PDF-1.7\n"u8.ToArray());
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Active))),
            (_, _) => Completed(Json(Result)),
            ExpectDelete());
        var client = CreateClient(home.Root, transport, ForceUpload);
        using var lifetime = (IDisposable)client;
        var describer = new ResourceDescriber(() => client, "system", null, _ => "describe");

        Assert.Equal("done", await describer.DescribeFileAsync(ResourceKind.Document, path, null, default));
        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public async Task DescribeVideo_DeletesAFileRejectedBeforeInference()
    {
        using var home = new TemporaryDirectory();
        var expired = Active.Replace("\"state\":\"ACTIVE\"",
            "\"state\":\"ACTIVE\",\"expirationTime\":\"2000-01-01T00:00:00Z\"", StringComparison.Ordinal);
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(expired))),
            ExpectDelete());
        var client = CreateClient(home.Root, transport, ForceUpload);
        using var lifetime = (IDisposable)client;
        var content = new Attachment();
        var upload = Assert.IsAssignableFrom<IMultimodalFileUploadClient>(client);

        await Assert.ThrowsAsync<FileAttachmentPreparationException>(() => upload.CompleteWithUploadAsync(Request(content), content));
        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public async Task Files_WaitsForProcessingAndKeepsTheKeyOffTheUploadUrl()
    {
        var transport = new ScriptedTransport(
            (request, _) =>
            {
                Assert.Equal(UploadPath, request.RequestUri!.AbsolutePath);
                AssertHeader(request, "x-goog-api-key", Key);
                AssertHeader(request, "X-Goog-Upload-Protocol", "resumable");
                AssertHeader(request, "X-Goog-Upload-Command", "start");
                AssertHeader(request, "X-Goog-Upload-Header-Content-Length", "3");
                AssertHeader(request, "X-Goog-Upload-Header-Content-Type", "audio/wav");
                return Completed(UploadStarted());
            },
            async (request, token) =>
            {
                Assert.Equal(UploadUri, request.RequestUri!.AbsoluteUri);
                Assert.False(request.Headers.Contains("x-goog-api-key"));
                AssertHeader(request, "X-Goog-Upload-Offset", "0");
                AssertHeader(request, "X-Goog-Upload-Command", "upload, finalize");
                Assert.Equal(3L, request.Content!.Headers.ContentLength);
                Assert.Equal("audio/wav", request.Content.Headers.ContentType!.MediaType);
                Assert.Equal("wav"u8.ToArray(), await request.Content.ReadAsByteArrayAsync(token));
                return Json(UploadFile(Processing));
            },
            (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(FileUri, request.RequestUri!.AbsoluteUri);
                AssertHeader(request, "x-goog-api-key", Key);
                return Completed(Json(Active));
            });
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromSeconds(10), pollInterval: TimeSpan.Zero);
        using var source = new MemoryStream("wav"u8.ToArray());

        var file = await files.UploadAsync(source, source.Length, "audio/wav", CancellationToken.None);

        Assert.Equal("files/first-file", file.Name);
        Assert.Equal(FileUri, file.Uri.AbsoluteUri);
        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public async Task Files_RetriesTransientMetadataFailuresWithoutResendingTheUpload()
    {
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Processing))),
            (request, _) =>
            {
                AssertPoll(request);
                return Task.FromException<HttpResponseMessage>(new HttpRequestException("connection interrupted"));
            },
            (request, _) =>
            {
                AssertPoll(request);
                return Completed(Json("private provider details", HttpStatusCode.ServiceUnavailable));
            },
            (request, _) =>
            {
                AssertPoll(request);
                return Completed(Json(Active));
            });
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromSeconds(10), pollInterval: TimeSpan.Zero);
        using var source = new MemoryStream("wav"u8.ToArray());

        var file = await files.UploadAsync(source, source.Length, "audio/wav", CancellationToken.None);

        Assert.Equal(FileUri, file.Uri.AbsoluteUri);
        Assert.Equal(0, transport.Pending);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, 1)]
    [InlineData(HttpStatusCode.TooManyRequests, 4)]
    public async Task Files_BoundsMetadataRetries(HttpStatusCode status, int polls)
    {
        var steps = new List<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>
        {
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Processing)))
        };
        for (var index = 0; index < polls; index++)
        {
            steps.Add((request, _) =>
            {
                AssertPoll(request);
                return Completed(Json("private provider details", status));
            });
        }

        var transport = new ScriptedTransport(steps.ToArray());
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromSeconds(10), pollInterval: TimeSpan.Zero);
        using var source = new MemoryStream("wav"u8.ToArray());

        var failure = await Assert.ThrowsAsync<GeminiException>(() =>
            files.UploadAsync(source, source.Length, "audio/wav", CancellationToken.None));

        Assert.Equal((int)status, failure.StatusCode);
        Assert.Equal(0, transport.Pending);
    }

    [Theory]
    [InlineData("https://example.test/upload/v1beta/files?upload_id=secret")]
    [InlineData("http://generativelanguage.googleapis.com/upload/v1beta/files?upload_id=secret")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/files?upload_id=secret")]
    public async Task Files_RejectsAnUploadUrlOutsideTheTrustedEndpoint(string location)
    {
        var transport = new ScriptedTransport((_, _) => Completed(UploadStarted(location)));
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromSeconds(10));
        using var source = new MemoryStream("wav"u8.ToArray());

        var failure = await Assert.ThrowsAsync<GeminiException>(() =>
            files.UploadAsync(source, source.Length, "audio/wav", CancellationToken.None));

        Assert.Equal("Gemini returned an invalid file upload URL.", failure.Message);
        Assert.Equal(1, transport.Sends);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Files_TimeoutDuringPollingDoesNotRestartTheUpload(bool retryAfter)
    {
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Processing))),
            async (request, token) =>
            {
                AssertPoll(request);
                if (retryAfter)
                {
                    var response = Json("temporarily unavailable", HttpStatusCode.ServiceUnavailable);
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
                    return response;
                }

                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException();
            });
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromSeconds(1), pollInterval: TimeSpan.Zero);
        using var source = new MemoryStream("wav"u8.ToArray());

        await Assert.ThrowsAsync<TimeoutException>(() =>
            files.UploadAsync(source, source.Length, "audio/wav", CancellationToken.None));

        Assert.Equal(3, transport.Sends);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", "The provider rejected the credentials or permissions for the file upload.")]
    [InlineData(HttpStatusCode.Forbidden, "", "The provider rejected the credentials or permissions for the file upload.")]
    [InlineData(HttpStatusCode.BadRequest, "API_KEY_INVALID", "The provider rejected the credentials or permissions for the file upload.")]
    [InlineData(HttpStatusCode.BadRequest, "UNKNOWN_REASON", "The model request attachment could not be prepared.")]
    [InlineData(HttpStatusCode.TooManyRequests, "", "The provider's file upload quota or rate limit was reached.")]
    [InlineData(HttpStatusCode.GatewayTimeout, "", "The file upload or processing timed out.")]
    public async Task DescribeVideo_ReportsSafeUploadFailures(
        HttpStatusCode status, string reason, string message)
    {
        using var home = new TemporaryDirectory();
        const string fileName = "clip.mp4";
        var path = Path.Combine(home.Root, fileName);
        await using (var stream = File.Create(path))
        {
            await stream.WriteAsync("0000ftypisom"u8.ToArray());
            stream.SetLength(ResourceFile.MaximumBytes + 1L);
        }

        var transport = new ScriptedTransport((request, _) =>
        {
            Assert.Equal(UploadPath, request.RequestUri!.AbsolutePath);
            var body = $$$"""
                {"error":{"message":"private-provider-detail","details":[
                  {"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"{{{reason}}}"}]}}
                """;
            return Completed(Json(body, status));
        });
        var client = CreateClient(home.Root, transport);
        using var lifetime = (IDisposable)client;
        var describer = new ResourceDescriber(() => client, "system", null, _ => "describe");
        var tool = new DescribeResourceTool(new Workspace(home.Root), ResourceKind.Video, describer);
        var call = new ToolCall("1", tool.Definition.Name, $$"""{"path":"{{fileName}}"}""", ToolInputKind.Json);

        var result = await tool.InvokeAsync(call);

        Assert.Equal(ToolResultStatus.Failure, result.Status);
        Assert.Equal("The video model failed: " + message, result.Text);
        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public async Task Files_CallerCancellationDoesNotRestartTheUpload()
    {
        using var cancellation = new CancellationTokenSource();
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json("""{"file":{"name":"files/first-file"}}""")),
            (_, token) =>
            {
                cancellation.Cancel();
                return Task.FromCanceled<HttpResponseMessage>(token);
            });
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromSeconds(10), pollInterval: TimeSpan.Zero);
        using var source = new MemoryStream("wav"u8.ToArray());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            files.UploadAsync(source, source.Length, "audio/wav", cancellation.Token));

        Assert.Equal(3, transport.Sends);
    }

    [Fact]
    public async Task Factory_ReusesReadyGeminiFileAcrossClientsWithoutSavingUploadUrl()
    {
        using var home = new TemporaryDirectory();
        var active = Active.Replace("\"ACTIVE\"", "\"ACTIVE\",\"expirationTime\":\"2099-01-01T00:00:00Z\"", StringComparison.Ordinal);
        async Task<HttpResponseMessage> Infer(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Contains(FileUri, await request.Content!.ReadAsStringAsync(token), StringComparison.Ordinal);
            return Json(Result);
        }

        var first = new ScriptedTransport((_, _) => Completed(UploadStarted()), (_, _) => Completed(Json(UploadFile(active))), Infer);
        var second = new ScriptedTransport(Infer);
        foreach (var transport in new[] { first, second })
        {
            var client = CreateClient(home.Root, transport, inlineRequestLimit: ForceUpload);
            using var lifetime = (IDisposable)client;
            var content = new Attachment();
            await Assert.IsAssignableFrom<IMultimodalFileUploadClient>(client).CompleteWithUploadAsync(Request(content), content);
            Assert.Equal(0, transport.Pending);
        }

        var database = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(home.Root, "references.db")));
        Assert.DoesNotContain(UploadUri, database, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, database, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Factory_OptedInDescriptionUsesUploadThenFileDataAndSkipsPersistentReuse()
    {
        using var home = new TemporaryDirectory();
        var transport = new ScriptedTransport(
            (request, _) =>
            {
                Assert.Equal(UploadPath, request.RequestUri!.AbsolutePath);
                Assert.False(request.Headers.Contains("x-chat-only"));
                AssertHeader(request, "X-Goog-Upload-Header-Content-Type", "video/quicktime");
                return Completed(UploadStarted());
            },
            (request, _) =>
            {
                Assert.False(request.Headers.Contains("x-chat-only"));
                Assert.False(request.Headers.Contains("x-goog-api-key"));
                return Completed(Json(UploadFile(Active)));
            },
            async (request, token) =>
            {
                AssertHeader(request, "x-chat-only", "preserved");
                Assert.EndsWith(":generateContent", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
                using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var media = payload.RootElement.GetProperty("contents")[0].GetProperty("parts")[1].GetProperty("fileData");
                Assert.Equal(FileUri, media.GetProperty("fileUri").GetString());
                Assert.Equal("video/quicktime", media.GetProperty("mimeType").GetString());
                return Json(Result);
            },
            ExpectDelete());
        var client = CreateClient(home.Root, transport, inlineRequestLimit: ForceUpload, reuse: false);
        using var lifetime = (IDisposable)client;
        var content = new Attachment();
        var upload = Assert.IsAssignableFrom<IMultimodalFileUploadClient>(client);

        var response = await upload.CompleteWithUploadAsync(Request(content), content);

        var reply = Assert.IsType<MultimodalMessage>(Assert.Single(Assert.Single(response.Candidates).Items));
        Assert.Equal("done", Assert.IsType<TextContent>(Assert.Single(reply.Contents)).Text);
        Assert.False(File.Exists(Path.Combine(home.Root, "references.db")));
        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public async Task Factory_OptInKeepsSmallDescriptionRequestsInline()
    {
        using var home = new TemporaryDirectory();
        var transport = new ScriptedTransport(async (request, token) =>
        {
            Assert.EndsWith(":generateContent", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var media = payload.RootElement.GetProperty("contents")[0].GetProperty("parts")[1].GetProperty("inlineData");
            Assert.Equal("video/mp4", media.GetProperty("mimeType").GetString());
            return Json(Result);
        });
        var client = CreateClient(home.Root, transport);
        using var lifetime = (IDisposable)client;

        await client.CompleteAsync(new MultimodalChatRequest(
            [new MultimodalMessage(MultimodalChatRole.User,
                [new TextContent("describe"), new VideoContent(new VideoMedia(
                    new InlineMediaSource("mp4"u8.ToArray()), new MediaMimeType("video/mp4")))])]));

        Assert.Equal(1, transport.Sends);
    }

    [Theory]
    [InlineData(ResourceKind.Audio, 14_999_000, false, false)]
    [InlineData(ResourceKind.Audio, 14_999_000, true, true)]
    [InlineData(ResourceKind.Audio, 16_000_000, false, true)]
    [InlineData(ResourceKind.Video, 14_999_000, false, false)]
    [InlineData(ResourceKind.Video, 14_999_000, true, true)]
    [InlineData(ResourceKind.Video, 16_000_000, false, true)]
    public async Task DescribeMedia_RoutesByTheEncodedRequestSize(
        ResourceKind kind, int length, bool longPrompt, bool upload)
    {
        using var home = new TemporaryDirectory();
        var (fileName, signature, mimeType) = kind switch
        {
            ResourceKind.Audio => ("track.wav", "RIFF0000WAVE"u8.ToArray(), "audio/wav"),
            ResourceKind.Video => ("clip.mp4", "0000ftypisom"u8.ToArray(), "video/mp4"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var path = Path.Combine(home.Root, fileName);
        await using (var stream = File.Create(path))
        {
            await stream.WriteAsync(signature);
            stream.SetLength(length);
        }

        var prompt = longPrompt ? new string('音', 512) : "describe";
        async Task<HttpResponseMessage> DescribeAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.EndsWith(":generateContent", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            Assert.InRange(request.Content!.Headers.ContentLength!.Value, 1, 20_000_000);
            using var payload = JsonDocument.Parse(await request.Content.ReadAsStreamAsync(token));
            var parts = payload.RootElement.GetProperty("contents")[0].GetProperty("parts");
            Assert.Equal(prompt, parts[0].GetProperty("text").GetString());
            var media = parts[1].GetProperty(upload ? "fileData" : "inlineData");
            Assert.Equal(mimeType, media.GetProperty("mimeType").GetString());
            if (upload)
            {
                Assert.Equal(FileUri, media.GetProperty("fileUri").GetString());
            }

            return Json(Result);
        }

        var transport = upload
            ? new ScriptedTransport(
                (request, _) =>
                {
                    Assert.Equal(UploadPath, request.RequestUri!.AbsolutePath);
                    AssertHeader(request, "X-Goog-Upload-Header-Content-Type", mimeType);
                    AssertHeader(request, "X-Goog-Upload-Header-Content-Length", length.ToString(
                        System.Globalization.CultureInfo.InvariantCulture));
                    return Completed(UploadStarted());
                },
                async (request, token) =>
                {
                    Assert.Equal(UploadUri, request.RequestUri!.AbsoluteUri);
                    await using var expected = File.OpenRead(path);
                    await using var sent = await request.Content!.ReadAsStreamAsync(token);
                    Assert.Equal(await SHA256.HashDataAsync(expected, token), await SHA256.HashDataAsync(sent, token));
                    return Json(UploadFile(Active));
                },
                DescribeAsync)
            : new ScriptedTransport(DescribeAsync);
        var client = CreateClient(home.Root, transport, strategy: "largeOnly");
        using var lifetime = (IDisposable)client;
        var describer = new ResourceDescriber(() => client, "system", null, _ => prompt);

        Assert.Equal("done", await describer.DescribeFileAsync(kind, path, null, default));
        Assert.Equal(0, transport.Pending);
    }

    [Theory]
    [InlineData(ResourceKind.Video, "clip.mp4", "video/mp4", "0000ftypisom", 21_000_000, false)]
    [InlineData(ResourceKind.Audio, "track.wav", "audio/wav", "RIFF0000WAVE", 21_000_000, false)]
    [InlineData(ResourceKind.Document, "report.pdf", "application/pdf", "%PDF-1.7\n", 21_000_000, false)]
    [InlineData(ResourceKind.Video, "clip.mp4", "video/mp4", "0000ftypisom", 80_000_000, true)]
    public async Task DescribeMedia_UsesGeminisInlineLimitForFilesAboveTheHostLimit(
        ResourceKind kind, string fileName, string mimeType, string signature, int length, bool upload)
    {
        using var home = new TemporaryDirectory();
        var path = Path.Combine(home.Root, fileName);
        await using (var stream = File.Create(path))
        {
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(signature));
            stream.SetLength(length);
        }

        var steps = new List<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>();
        if (upload)
        {
            steps.Add((_, _) => Completed(UploadStarted()));
            steps.Add(async (request, token) =>
            {
                await using var sent = await request.Content!.ReadAsStreamAsync(token);
                Assert.Equal(length, await CountAsync(sent, token));
                return Json(UploadFile(Active));
            });
        }

        steps.Add(async (request, token) =>
        {
            Assert.EndsWith(":generateContent", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            var body = await request.Content!.ReadAsStringAsync(token);
            using var payload = JsonDocument.Parse(body);
            var part = payload.RootElement.GetProperty("contents")[0].GetProperty("parts")[1];
            if (upload)
            {
                Assert.Equal(FileUri, part.GetProperty("fileData").GetProperty("fileUri").GetString());
            }
            else
            {
                Assert.Equal(mimeType, part.GetProperty("inlineData").GetProperty("mimeType").GetString());
                Assert.InRange(body.Length, length / 3 * 4, 100_000_000);
            }

            return Json(Result);
        });
        if (upload)
        {
            steps.Add(ExpectDelete());
        }

        var transport = new ScriptedTransport(steps.ToArray());
        // An 80 MB file encodes to about 107 MB, which exceeds the limit, so it must upload.
        var client = CreateClient(home.Root, transport, inlineRequestLimit: 100_000_000, strategy: "largeOnly");
        using var lifetime = (IDisposable)client;
        var describer = new ResourceDescriber(() => client, "system", null, _ => "describe");

        Assert.Equal("done", await describer.DescribeFileAsync(kind, path, null, default));
        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public async Task DescribeMedia_CountsPromptAndOverridesWhenDecidingToUpload()
    {
        using var home = new TemporaryDirectory();
        var path = Path.Combine(home.Root, "clip.mp4");
        await using (var stream = File.Create(path))
        {
            await stream.WriteAsync("0000ftypisom"u8.ToArray());
            stream.SetLength(21_000_000);
        }

        // 21,000,000 bytes encode to 28,000,000 characters, so the prompt tips it over a 28.5 MB limit.
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Active))),
            (_, _) => Completed(Json(Result)),
            ExpectDelete());
        var client = CreateClient(home.Root, transport, inlineRequestLimit: 28_500_000);
        using var lifetime = (IDisposable)client;
        var describer = new ResourceDescriber(() => client, "system", null, _ => new string('x', 600_000));

        Assert.Equal("done", await describer.DescribeFileAsync(ResourceKind.Video, path, null, default));
        Assert.Equal(0, transport.Pending);
    }

    private static async Task<long> CountAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            total += read;
        }

        return total;
    }

    [Fact]
    public async Task Factory_ProcessingFailureStopsBeforeInference()
    {
        using var home = new TemporaryDirectory();
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json("""{"file":{"name":"files/first-file","state":"FAILED","error":{"message":"private details"}}}""")),
            ExpectDelete());
        var client = CreateClient(home.Root, transport, inlineRequestLimit: ForceUpload);
        using var lifetime = (IDisposable)client;
        var content = new Attachment();

        var exception = await Assert.ThrowsAsync<FileAttachmentPreparationException>(() =>
            Assert.IsAssignableFrom<IMultimodalFileUploadClient>(client).CompleteWithUploadAsync(Request(content), content));

        Assert.Equal("Gemini could not process the uploaded file.", exception.InnerException!.Message);
        Assert.Equal(3, transport.Sends);
    }

    [Fact]
    public async Task Factory_IndeterminateFinalizeFailureDoesNotUploadAgainOrSendInference()
    {
        using var home = new TemporaryDirectory();
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Task.FromException<HttpResponseMessage>(new TimeoutException("private-upload-detail")));
        var client = CreateClient(home.Root, transport, inlineRequestLimit: ForceUpload);
        using var lifetime = (IDisposable)client;
        var content = new Attachment();

        var exception = await Assert.ThrowsAsync<FileAttachmentPreparationException>(() =>
            Assert.IsAssignableFrom<IMultimodalFileUploadClient>(client).CompleteWithUploadAsync(Request(content), content));

        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.DoesNotContain("private-upload-detail", exception.Message, StringComparison.Ordinal);
        Assert.Equal(2, transport.Sends);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Factory_ReplaysOnlyWhenFilesLookupConfirmsTheRejectedReferenceIsMissing(bool missing)
    {
        using var home = new TemporaryDirectory();
        var steps = new List<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>
        {
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Active))),
            (_, _) => Completed(Json("""{"error":{"status":"NOT_FOUND","message":"private provider details"}}""", HttpStatusCode.NotFound)),
            (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(FileUri, request.RequestUri!.AbsoluteUri);
                return Completed(Json(Active, missing ? HttpStatusCode.NotFound : HttpStatusCode.OK));
            },
            ExpectDelete()
        };
        if (missing)
        {
            const string nextUri = Host + "/v1beta/files/second-file";
            steps.Add((_, _) => Completed(UploadStarted()));
            steps.Add((_, _) => Completed(Json(UploadFile(Active.Replace("first-file", "second-file", StringComparison.Ordinal)))));
            steps.Add(async (request, token) =>
            {
                Assert.Contains(nextUri, await request.Content!.ReadAsStringAsync(token), StringComparison.Ordinal);
                return Json(Result);
            });
            steps.Add(ExpectDelete("second-file"));
        }

        var transport = new ScriptedTransport(steps.ToArray());
        var client = CreateClient(home.Root, transport, inlineRequestLimit: ForceUpload);
        using var lifetime = (IDisposable)client;
        var content = new Attachment();
        var upload = Assert.IsAssignableFrom<IMultimodalFileUploadClient>(client);
        if (missing)
        {
            await upload.CompleteWithUploadAsync(Request(content), content);
        }
        else
        {
            var exception = await Assert.ThrowsAsync<GeminiException>(() => upload.CompleteWithUploadAsync(Request(content), content));
            Assert.Equal(404, exception.StatusCode);
            Assert.Equal("Gemini description request failed (HTTP 404).", exception.Message);
        }

        Assert.Equal(0, transport.Pending);
        Assert.Equal(missing ? 9 : 5, transport.Sends);
    }

    [Theory]
    [InlineData(1024L, false)]
    [InlineData(3L * 1024 * 1024, true)]
    public async Task Files_GiveTheUploadItsOwnDeadlineScaledToTheFileSize(long length, bool succeeds)
    {
        var transport = new ScriptedTransport(
            async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(600), token);
                return UploadStarted();
            },
            async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1500), token);
                return Json(UploadFile(Active));
            },
            ExpectDelete());
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromSeconds(1), pollInterval: TimeSpan.Zero);
        using var source = new MemoryStream("wav"u8.ToArray());

        if (succeeds)
        {
            var file = await files.UploadAsync(source, length, "audio/wav", CancellationToken.None);
            Assert.Equal(FileUri, file.Uri.AbsoluteUri);
        }
        else
        {
            await Assert.ThrowsAsync<TimeoutException>(() =>
                files.UploadAsync(source, length, "audio/wav", CancellationToken.None));
        }
    }

    [Fact]
    public async Task Files_ProcessingTimeoutRemovesTheUploadedFile()
    {
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Processing))),
            async (_, token) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                throw new InvalidOperationException();
            },
            ExpectDelete());
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromMilliseconds(300), pollInterval: TimeSpan.Zero);
        using var source = new MemoryStream("wav"u8.ToArray());

        await Assert.ThrowsAsync<TimeoutException>(() =>
            files.UploadAsync(source, source.Length, "audio/wav", CancellationToken.None));

        Assert.Equal(4, transport.Sends);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "")]
    [InlineData(HttpStatusCode.Forbidden, "PERMISSION_DENIED")]
    public async Task Files_ConfirmsAFileIsMissingAfterTransientFailures(HttpStatusCode status, string reason)
    {
        var transport = new ScriptedTransport(
            (request, _) =>
            {
                AssertPoll(request);
                return Task.FromException<HttpResponseMessage>(new HttpRequestException("connection interrupted"));
            },
            (request, _) =>
            {
                AssertPoll(request);
                return Completed(Json("private provider details", HttpStatusCode.ServiceUnavailable));
            },
            (request, _) =>
            {
                AssertPoll(request);
                return Completed(Json($$$"""{"error":{"status":"{{{reason}}}","message":"private provider details"}}""", status));
            });
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromSeconds(10), pollInterval: TimeSpan.Zero);

        Assert.True(await files.IsMissingAsync("files/first-file", CancellationToken.None));
        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public async Task Files_DoesNotTreatAnUnknownOutcomeAsMissing()
    {
        var steps = Enumerable.Repeat<Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>>(
            (_, _) => Completed(Json("private provider details", HttpStatusCode.ServiceUnavailable)), 4).ToArray();
        var transport = new ScriptedTransport(steps);
        using var http = new HttpClient(transport);
        var files = new GeminiFilesClient(http, Key, TimeSpan.FromSeconds(10), pollInterval: TimeSpan.Zero);

        var failure = await Assert.ThrowsAsync<GeminiException>(() =>
            files.IsMissingAsync("files/first-file", CancellationToken.None));

        Assert.Equal(503, failure.StatusCode);
        Assert.Equal(4, transport.Sends);
    }

    [Fact]
    public async Task Factory_ReplaysWhenGeminiRejectsAMissingFileWithPermissionDenied()
    {
        using var home = new TemporaryDirectory();
        const string denied = """{"error":{"status":"PERMISSION_DENIED","message":"private provider details"}}""";
        var transport = new ScriptedTransport(
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Active))),
            (_, _) => Completed(Json(denied, HttpStatusCode.Forbidden)),
            (_, _) => Completed(Json(denied, HttpStatusCode.Forbidden)),
            ExpectDelete(),
            (_, _) => Completed(UploadStarted()),
            (_, _) => Completed(Json(UploadFile(Active.Replace("first-file", "second-file", StringComparison.Ordinal)))),
            (_, _) => Completed(Json(Result)),
            ExpectDelete("second-file"));
        var client = CreateClient(home.Root, transport, inlineRequestLimit: ForceUpload);
        using var lifetime = (IDisposable)client;
        var content = new Attachment();

        await Assert.IsAssignableFrom<IMultimodalFileUploadClient>(client).CompleteWithUploadAsync(Request(content), content);

        Assert.Equal(0, transport.Pending);
    }

    [Fact]
    public void Factory_UploadsUseATransportWithoutAClientWideTimeout()
    {
        using var home = new TemporaryDirectory();
        var timeouts = new List<TimeSpan>();
        var factory = new GeminiClientFactory(timeout =>
        {
            timeouts.Add(timeout);
            return new ScriptedTransport();
        });

        using var client = (IDisposable)factory.CreateMultimodal(Settings(filesApi: true), new ProviderCredential(Key),
            () => new ProviderRequestContext("test", null, _ => { }), new MultimodalFileRequests(home.Root));

        Assert.Contains(Timeout.InfiniteTimeSpan, timeouts);
        Assert.Contains(TimeSpan.FromMinutes(10), timeouts);
    }

    [Fact]
    public void Factory_WithoutOptInDoesNotExposeTheUploadCapability()
    {
        using var home = new TemporaryDirectory();
        var factory = new GeminiClientFactory(_ => throw new InvalidOperationException());
        var client = factory.CreateMultimodal(Settings(filesApi: false), new ProviderCredential(Key),
            () => new ProviderRequestContext("test", null, _ => { }), new MultimodalFileRequests(home.Root));
        using var lifetime = (IDisposable)client;

        Assert.IsNotAssignableFrom<IMultimodalFileUploadClient>(client);
    }

    private static IStreamingMultimodalChatClient CreateClient(
        string root, ScriptedTransport transport, int inlineRequestLimit = 20_000_000,
        Action<bool>? report = null, IPluginRawHook? hook = null, bool reuse = true, string strategy = "auto")
    {
        var factory = new GeminiClientFactory(_ => transport, inlineRequestLimit);
        var credential = new ProviderCredential(Key);
        if (hook is not null)
        {
            var pipeline = new PluginHookPipeline([], rawHooks: [hook]);
            credential = credential with
            {
                InferenceHooks = new PluginHttpHooks(() => pipeline, () =>
                    new PluginHttpContext("gemini", "model", "gemini", PluginHttpPurpose.Turn, "session", null))
            };
        }

        return factory.CreateMultimodal(Settings(filesApi: true, reuse, strategy), credential,
            () => new ProviderRequestContext("test", null, _ => { }) { ReportAttachmentUpload = report },
            new MultimodalFileRequests(root));
    }

    private sealed class InferenceProbe(List<Uri> requests) : IPluginRawHook
    {
        public ValueTask<PluginHttpRequest?> RewriteHttpRequestAsync(
            PluginHttpRequest request, string provider, string model, CancellationToken cancellationToken)
        {
            requests.Add(request.Uri);
            return ValueTask.FromResult<PluginHttpRequest?>(null);
        }
    }

    private static HarnessSettings Settings(bool filesApi, bool reuse = true, string strategy = "auto")
    {
        var provider = new ProviderDefinition(
            new ProviderName("gemini"), ProviderProtocol.Gemini, new Uri(Host + "/v1beta/"),
            new Dictionary<string, ModelSettings> { ["model"] = new(8192, videoInput: true) },
            httpHeaders: new Dictionary<string, string?> { ["x-chat-only"] = "preserved" }, filesApi: filesApi, fileReuse: reuse, fileUploadStrategy: strategy);
        return new HarnessSettings(provider.Name, "model", ApprovalMode.Default, 0.8, new ProviderCatalog([provider]));
    }

    private static MultimodalChatRequest Request(Attachment content) => new(
        [new MultimodalMessage(MultimodalChatRole.User,
            [new TextContent("describe"), new VideoContent(new VideoMedia(
                new ReplayableStreamMediaSource(_ => ValueTask.FromResult(content.OpenRead()), content.Length),
                new MediaMimeType("video/mov")))])]);

    private static string UploadFile(string file) => $$"""{"file":{{file}}}""";

    private static void AssertHeader(HttpRequestMessage request, string name, string value) =>
        Assert.Equal(value, Assert.Single(request.Headers.GetValues(name)));

    private static void AssertPoll(HttpRequestMessage request)
    {
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(FileUri, request.RequestUri!.AbsoluteUri);
        AssertHeader(request, "x-goog-api-key", Key);
    }

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> ExpectDelete(
        string id = "first-file") =>
        (request, _) =>
        {
            Assert.Equal(HttpMethod.Delete, request.Method);
            Assert.Equal($"{Host}/v1beta/files/{id}", request.RequestUri!.AbsoluteUri);
            AssertHeader(request, "x-goog-api-key", Key);
            return Completed(Json("{}"));
        };

    private static HttpResponseMessage UploadStarted(string location = UploadUri)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.Add("X-Goog-Upload-URL", location);
        return response;
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<HttpResponseMessage> Completed(HttpResponseMessage message) => Task.FromResult(message);

    private sealed class ScriptedTransport(params Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[] steps)
        : HttpMessageHandler
    {
        public int Sends { get; private set; }
        public int Pending => steps.Length - Sends;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.True(Sends < steps.Length, "Unexpected HTTP request.");
            return steps[Sends++](request, cancellationToken);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("crystal-gemini-");
        public string Root => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class Attachment : IAttachmentContent
    {
        private static readonly byte[] Bytes = "video"u8.ToArray();
        public long Length => Bytes.Length;
        public ImmutableArray<byte> ContentHash { get; } = SHA256.HashData(Bytes).ToImmutableArray();
        public Stream OpenRead() => new MemoryStream(Bytes, writable: false);
    }
}
