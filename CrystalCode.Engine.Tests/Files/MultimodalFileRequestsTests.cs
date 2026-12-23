using System.Collections.Immutable;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

using Xunit;

using Crystal;
using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Home.Settings;
using CrystalCode.Engine.Plugins;
using CrystalCode.Engine.Plugins.Interfaces;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tests.Approvals;
using CrystalCode.Engine.Tests.Home;
using CrystalCode.Engine.Tests.Sessions;
using CrystalCode.Engine.Tests.Tools;
using CrystalCode.Engine.Tests.Tools.Questions;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Engine.Tests.Files;

public sealed class MultimodalFileRequestsTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0x00];

    private static readonly FileReferenceScope Scope =
        new("test-files", "test-endpoint", "test-scope", SHA256.HashData("profile"u8).ToImmutableArray());

    [Fact]
    public async Task SessionMultimodalFactory_ReceivesPreparationAndUsesItForTheRequest()
    {
        using var home = new TemporaryHome();
        using var workspace = new TemporaryWorkspace();
        using var input = new MemoryStream(Png);
        using var content = await AttachmentSnapshot.CreateAsync(input, Png.Length);
        var factory = new TestFactory(content);
        var plugins = new PluginRegistry();
        plugins.Add(new WorkspaceToolsPlugin());
        plugins.Add(factory);
        var provider = new ProviderDefinition(
            new ProviderName("test-files"),
            ProviderProtocol.Ollama,
            new Uri("http://localhost:11434/"),
            new Dictionary<string, ModelSettings> { ["vision"] = new(200_000, imageInput: true) });
        var settings = new HarnessSettings(provider.Name, "vision", ApprovalMode.Default, 0.8, new ProviderCatalog([provider]));
        var observer = new RecordingSessionObserver();
        var session = CodingSession.Create(
            settings,
            new DiskSettingsStore(home.Home),
            new CredentialStore(home.Home),
            home.Home,
            workspace.Path,
            new SessionFrontEnd(
                observer,
                new RecordingApprovalPrompt(ApprovalChoice.Deny),
                new FixedUserPrompt("unused"),
                new DecliningSessionChooser(),
                new ScriptedTrustPrompt(accept: false)),
            plugins);

        try
        {
            await session.StartAsync(CancellationToken.None);
            Assert.True(session.TryAttachImage(Png, out var image, out var error), error);
            await session.SubmitAsync(image!.TrustedMarker + " inspect this", CancellationToken.None);
            var turn = Assert.IsAssignableFrom<Task>(session.TurnTask);
            await turn;
            await session.CompleteTurnAsync(CancellationToken.None);

            Assert.Equal(1, factory.Uploads);
            Assert.Equal(1, factory.Sends);
            Assert.True(File.Exists(Path.Combine(home.Root, "references.db")));
        }
        finally
        {
            session.Close();
        }
    }

    [Fact]
    public async Task Complete_ReportsRemoteReuseSeparatelyFromInlineAndFreshUploads()
    {
        using var home = new TemporaryHome();
        using var content = await CreateContentAsync();
        var reported = new List<(int Reused, int Total)>();
        var requests = new MultimodalFileRequests(home.Root, (reused, total) => reported.Add((reused, total)));
        var uploaded = 0;
        var remote = ForUpload(content, () => $"file-{++uploaded}");
        var inline = FileRequestAttachment<string>.Inline("inline");

        await requests.CompleteAsync([inline], (_, _) => Task.FromResult(Response()));
        await requests.CompleteAsync([inline, remote], (_, _) => Task.FromResult(Response()));
        await requests.CompleteAsync([inline, remote], (_, _) => Task.FromResult(Response()));

        Assert.Equal([(0, 1), (1, 1)], reported);
        Assert.Equal(1, uploaded);
    }

    [Fact]
    public async Task Complete_ReplaysOnlyTheConfirmedMissingRemoteReference()
    {
        using var home = new TemporaryHome();
        using var content = await CreateContentAsync();
        var requests = new MultimodalFileRequests(home.Root);
        var uploaded = 0;
        var sent = 0;
        var attachment = ForUpload(content, () => $"file-{++uploaded}");

        var response = await requests.CompleteAsync<string>(
            [FileRequestAttachment<string>.Inline("inline"), attachment],
            (references, _) =>
            {
                sent++;
                Assert.Equal(new[] { "inline", $"file-{sent}" }, references.ToArray());
                return sent == 1
                    ? Task.FromException<MultimodalChatResponse>(new RemoteFileReferenceMissingException(1))
                    : Task.FromResult(Response());
            });

        Assert.Single(response.Candidates);
        Assert.Equal(2, sent);
        Assert.Equal(2, uploaded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stream_RejectsALateReferenceWithoutReplayingAfterTheFirstEvent(bool missingBeforeFirstEvent)
    {
        using var home = new TemporaryHome();
        using var content = await CreateContentAsync();
        var requests = new MultimodalFileRequests(home.Root);
        var uploaded = 0;
        var sent = 0;
        var disposed = 0;
        var received = new List<MultimodalChatStreamEvent>();
        var missing = new RemoteFileReferenceMissingException(0);

        async IAsyncEnumerable<MultimodalChatStreamEvent> SendAsync(
            ImmutableArray<string> references, [EnumeratorCancellation] CancellationToken token)
        {
            sent++;
            try
            {
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                Assert.Equal($"file-{sent}", Assert.Single(references));
                if (missingBeforeFirstEvent && sent == 1)
                {
                    throw missing;
                }

                yield return new MultimodalChatUsageReceived(new TokenUsage(1, 1, 0));
                throw missing;
            }
            finally
            {
                disposed++;
            }
        }

        var failure = await Assert.ThrowsAsync<RemoteFileReferenceMissingException>(async () =>
        {
            await foreach (var item in requests.StreamAsync([ForUpload(content, () => $"file-{++uploaded}")], SendAsync))
            {
                received.Add(item);
            }
        });

        Assert.Same(missing, failure);
        Assert.Single(received);
        var expectedSends = missingBeforeFirstEvent ? 2 : 1;
        Assert.Equal(expectedSends, sent);
        Assert.Equal(expectedSends, uploaded);
        Assert.Equal(expectedSends, disposed);
        var refreshed = await requests.CompleteAsync<string>(
            [ForUpload(content, () => $"file-{++uploaded}")],
            (references, _) =>
            {
                Assert.Equal($"file-{expectedSends + 1}", Assert.Single(references));
                return Task.FromResult(Response());
            });
        Assert.Single(refreshed.Candidates);
        Assert.Equal(expectedSends + 1, uploaded);
    }

    [Fact]
    public async Task Stream_LateRejectionKeepsAReplacementPublishedByAnotherRequest()
    {
        using var home = new TemporaryHome();
        using var content = await CreateContentAsync();
        var requests = new MultimodalFileRequests(home.Root);
        var uploaded = 0;
        var attachment = ForUpload(content, () => $"file-{++uploaded}");
        var missing = new RemoteFileReferenceMissingException(0);

        async IAsyncEnumerable<MultimodalChatStreamEvent> SendAsync(
            ImmutableArray<string> references, [EnumeratorCancellation] CancellationToken token)
        {
            Assert.Equal("file-1", Assert.Single(references));
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            yield return new MultimodalChatUsageReceived(new TokenUsage(1, 1, 0));
            throw missing;
        }

        await using var stream = requests.StreamAsync([attachment], SendAsync).GetAsyncEnumerator();
        Assert.True(await stream.MoveNextAsync());
        await requests.CompleteAsync<string>(
            [attachment],
            (references, _) => Assert.Single(references) == "file-1"
                ? Task.FromException<MultimodalChatResponse>(missing)
                : Task.FromResult(Response()));
        Assert.Equal(2, uploaded);

        var actual = await Assert.ThrowsAsync<RemoteFileReferenceMissingException>(() => stream.MoveNextAsync().AsTask());
        Assert.Same(missing, actual);
        await requests.CompleteAsync<string>([attachment], (references, _) =>
        {
            Assert.Equal("file-2", Assert.Single(references));
            return Task.FromResult(Response());
        });
        Assert.Equal(2, uploaded);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Complete_PreservesUnclassifiedHttpErrors(HttpStatusCode statusCode)
    {
        using var home = new TemporaryHome();
        var requests = new MultimodalFileRequests(home.Root);
        var failed = new HttpRequestException("Request failed.", inner: null, statusCode);
        var sent = 0;

        var actual = await Assert.ThrowsAsync<HttpRequestException>(() => requests.CompleteAsync<string>(
            [FileRequestAttachment<string>.Inline("inline")],
            (_, _) =>
            {
                sent++;
                return Task.FromException<MultimodalChatResponse>(failed);
            }));

        Assert.Same(failed, actual);
        Assert.Equal(1, sent);
        Assert.False(File.Exists(Path.Combine(home.Root, "references.db")));
    }

    [Fact]
    public async Task Complete_DoesNotReplayWhenTheReportedSlotIsInline()
    {
        using var home = new TemporaryHome();
        var requests = new MultimodalFileRequests(home.Root);
        var missing = new RemoteFileReferenceMissingException(0);
        var sent = 0;

        var actual = await Assert.ThrowsAsync<RemoteFileReferenceMissingException>(() => requests.CompleteAsync<string>(
            [FileRequestAttachment<string>.Inline("inline")],
            (_, _) =>
            {
                sent++;
                return Task.FromException<MultimodalChatResponse>(missing);
            }));

        Assert.Same(missing, actual);
        Assert.Equal(1, sent);
        Assert.False(File.Exists(Path.Combine(home.Root, "references.db")));
    }

    [Fact]
    public async Task Complete_UnknownUploadOutcomeStopsBeforeSending()
    {
        using var home = new TemporaryHome();
        using var content = await CreateContentAsync();
        var requests = new MultimodalFileRequests(home.Root);
        var uploadError = new TimeoutException("Upload outcome is unknown. token=private-upload-token");
        var uploaded = 0;
        var sent = false;
        var attachment = FileRequestAttachment<string>.Upload(content, Scope, Decode, (_, _) =>
        {
            uploaded++;
            return Task.FromException<FileUploadResult<string>>(uploadError);
        });

        var actual = await Assert.ThrowsAsync<FileAttachmentPreparationException>(() => requests.CompleteAsync<string>(
            [attachment],
            (_, _) =>
            {
                sent = true;
                return Task.FromResult(Response());
            }));

        Assert.Same(uploadError, actual.InnerException);
        Assert.Equal(0, actual.AttachmentIndex);
        Assert.False(SessionRetry.TryDescribe(actual, out _));
        Assert.Equal(actual.Message, SessionRetry.DescribeFailure(actual).Message);
        Assert.Equal(1, uploaded);
        Assert.False(sent);
    }

    [Fact]
    public async Task Stream_CleanupFailureDoesNotHideTheSendFailure()
    {
        using var home = new TemporaryHome();
        var requests = new MultimodalFileRequests(home.Root);
        var failed = new HttpRequestException("Request denied.", inner: null, HttpStatusCode.Unauthorized);
        var stream = new FaultedStream(failed);
        await using var enumerator = requests.StreamAsync<string>(
            [FileRequestAttachment<string>.Inline("inline")], (_, _) => stream).GetAsyncEnumerator();

        var actual = await Assert.ThrowsAsync<HttpRequestException>(() => enumerator.MoveNextAsync().AsTask());
        Assert.Same(failed, actual);
        Assert.Equal(1, stream.Disposals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stream_CancellationDuringPreparationPreventsTheSend(bool uploadThrowsOrdinaryError)
    {
        using var home = new TemporaryHome();
        using var content = await CreateContentAsync();
        using var cancelled = new CancellationTokenSource();
        var requests = new MultimodalFileRequests(home.Root);
        var sent = false;
        var attachment = FileRequestAttachment<string>.Upload(content, null, Decode, (_, token) =>
        {
            cancelled.Cancel();
            return uploadThrowsOrdinaryError
                ? Task.FromException<FileUploadResult<string>>(new IOException("Upload failed."))
                : Task.FromCanceled<FileUploadResult<string>>(token);
        });
        await using var enumerator = requests.StreamAsync<string>(
            [attachment],
            (_, _) =>
            {
                sent = true;
                return AsyncEnumerable.Empty<MultimodalChatStreamEvent>();
            }).GetAsyncEnumerator(cancelled.Token);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => enumerator.MoveNextAsync().AsTask());
        Assert.Equal(cancelled.Token, failure.CancellationToken);
        Assert.Null(failure.InnerException);
        Assert.False(sent);
        Assert.False(File.Exists(Path.Combine(home.Root, "references.db")));
    }

    private static MultimodalChatResponse Response() => new(
        [new MultimodalChatCandidate([new MultimodalMessage(MultimodalChatRole.Assistant, [new TextContent("done")])], FinishReason.Stop)]);

    private static ValueTask<string?> Decode(ImmutableArray<byte> handle, CancellationToken token) =>
        ValueTask.FromResult<string?>(Encoding.UTF8.GetString(handle.AsSpan()));

    private static FileRequestAttachment<string> ForUpload(AttachmentSnapshot content, Func<string> ready) =>
        FileRequestAttachment<string>.Upload(content, Scope, Decode, async (stream, token) =>
        {
            using var reader = new StreamReader(stream, leaveOpen: true);
            Assert.Equal("attachment bytes", await reader.ReadToEndAsync(token));
            var id = ready();
            return new FileUploadResult<string>(
                id, Encoding.UTF8.GetBytes(id).ToImmutableArray(), DateTimeOffset.UtcNow.AddHours(1));
        });

    private static async Task<AttachmentSnapshot> CreateContentAsync()
    {
        using var input = new MemoryStream("attachment bytes"u8.ToArray());
        return await AttachmentSnapshot.CreateAsync(input, 1024);
    }

    private sealed class FaultedStream(Exception failure)
        : IAsyncEnumerable<MultimodalChatStreamEvent>, IAsyncEnumerator<MultimodalChatStreamEvent>
    {
        public int Disposals { get; private set; }

        public MultimodalChatStreamEvent Current => throw new InvalidOperationException();

        public IAsyncEnumerator<MultimodalChatStreamEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
            this;

        public ValueTask<bool> MoveNextAsync() => ValueTask.FromException<bool>(failure);

        public ValueTask DisposeAsync()
        {
            Disposals++;
            return ValueTask.FromException(new IOException("Cleanup failed."));
        }
    }

    private sealed class TestFactory(AttachmentSnapshot content) : IPlugin, IChatClientFactory
    {
        public int Uploads { get; private set; }
        public int Sends { get; private set; }
        public string Name => "file-test";

        public PluginContribution Contribute() => new(clients: [this]);
        public bool CanCreate(ProviderProtocol protocol) => protocol == ProviderProtocol.Ollama;
        public IStreamingChatClient Create(HarnessSettings settings, string apiKey) => new ScriptedStreamingClient();

        public IStreamingMultimodalChatClient CreateMultimodal(
            HarnessSettings settings, ProviderCredential credential,
            Func<ProviderRequestContext> requestContext, MultimodalFileRequests fileRequests) =>
            new TestClient(fileRequests, FileRequestAttachment<string>.Upload(content, Scope, Decode, UploadAsync), () => Sends++);

        private async Task<FileUploadResult<string>> UploadAsync(Stream stream, CancellationToken token)
        {
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes, token);
            Assert.Equal(Png, bytes.ToArray());
            var id = $"file-{++Uploads}";
            return new FileUploadResult<string>(
                id, Encoding.UTF8.GetBytes(id).ToImmutableArray(), DateTimeOffset.UtcNow.AddHours(1));
        }

        private sealed class TestClient(
            MultimodalFileRequests files, FileRequestAttachment<string> attachment, Action sent) : IStreamingMultimodalChatClient
        {
            public MultimodalChatCapabilities Capabilities { get; } = new(
                [new MultimodalContentCapability(ContentModality.Text),
                    new MultimodalContentCapability(ContentModality.Image, [MediaSourceKind.Inline])],
                [new MultimodalContentCapability(ContentModality.Text)]);

            public Task<MultimodalChatResponse> CompleteAsync(
                MultimodalChatRequest request, CancellationToken cancellationToken = default) =>
                files.CompleteAsync([attachment], (_, _) => Task.FromResult(Response()), cancellationToken);

            public IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
                MultimodalChatRequest request, CancellationToken cancellationToken = default)
            {
                var image = Assert.Single(request.Items.OfType<MultimodalMessage>()
                    .SelectMany(message => message.Contents).OfType<ImageContent>());
                var source = Assert.IsType<InlineMediaSource>(image.Image.Source);
                Assert.Equal(Png, source.Data.ToArray());
                return files.StreamAsync([attachment], (references, _) => ModelEventsAsync(references), cancellationToken);
            }

            private async IAsyncEnumerable<MultimodalChatStreamEvent> ModelEventsAsync(ImmutableArray<string> references)
            {
                sent();
                Assert.Equal("file-1", Assert.Single(references));
                await Task.Yield();
                yield return new MultimodalMessageStarted(0, 0, MultimodalChatRole.Assistant);
                yield return new MultimodalMessageTextDelta(0, 0, 0, "done");
                yield return new MultimodalChatCandidateCompleted(0, FinishReason.Stop);
            }
        }
    }
}
