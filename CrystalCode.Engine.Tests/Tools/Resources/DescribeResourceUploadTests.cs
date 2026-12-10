using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Xunit;

using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Engine.Tests.Approvals;
using CrystalCode.Engine.Tests.Home;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Tests.Tools.Resources;

public sealed class DescribeResourceUploadTests
{
    private const int UploadLimit = ResourceFile.MaximumBytes + 64;

    [Theory]
    [InlineData(ResourceKind.Audio, "call.wav", "audio/wav")]
    [InlineData(ResourceKind.Video, "clip.mp4", "video/mp4")]
    [InlineData(ResourceKind.Document, "report.pdf", "application/pdf")]
    public async Task Describe_UploadsTheValidatedSnapshotAndReusesItsReference(
        ResourceKind kind, string fileName, string mimeType)
    {
        using var root = new TemporaryWorkspace();
        using var home = new TemporaryHome();
        var path = Path.Combine(root.Path, fileName);
        WriteLargeMedia(path, kind);
        var client = new UploadClient(home.Root, UploadLimit);
        var tool = CreateTool(root, kind, () => client);

        var first = await tool.InvokeAsync(Call(kind, fileName));
        var second = await tool.InvokeAsync(Call(kind, fileName));

        Assert.Equal(ToolResultStatus.Success, first.Status);
        Assert.Equal("description", second.Text);
        Assert.Equal(ResourceKinds.Modality(kind), client.LimitModality);
        Assert.Equal(mimeType, client.MimeType);
        Assert.Equal(ResourceFile.MaximumBytes + 1L, client.AttachmentLength);
        Assert.Equal(1, client.Uploads);
        Assert.Equal(2, client.Sends);
        Assert.Equal(0, client.InlineSends);
        Assert.Empty(client.Request!.Tools);
        Assert.Throws<ObjectDisposedException>(() => client.Content!.OpenRead());
    }

    [Fact]
    public async Task Describe_SmallFileStaysInlineWithAnUploadCapableClient()
    {
        using var root = new TemporaryWorkspace();
        using var home = new TemporaryHome();
        await File.WriteAllTextAsync(Path.Combine(root.Path, "report.pdf"), "%PDF-1.7");
        var client = new UploadClient(home.Root, UploadLimit);

        var result = await CreateTool(root, ResourceKind.Document, () => client)
            .InvokeAsync(Call(ResourceKind.Document, "report.pdf"));

        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Equal(1, client.InlineSends);
        Assert.Equal(0, client.Uploads);
        Assert.False(File.Exists(Path.Combine(home.Root, "references.db")));
    }

    [Fact]
    public async Task Describe_RejectsAnOversizedImageBeforeOpeningAnUploadCapableClient()
    {
        using var root = new TemporaryWorkspace();
        using var home = new TemporaryHome();
        WriteLargeMedia(Path.Combine(root.Path, "shot.png"), ResourceKind.Image);
        var client = new UploadClient(home.Root, UploadLimit);
        var opened = false;
        var tool = CreateTool(root, ResourceKind.Image, () =>
        {
            opened = true;
            return client;
        });

        var result = await tool.InvokeAsync(Call(ResourceKind.Image, "shot.png"));

        Assert.Equal(ToolResultStatus.Failure, result.Status);
        Assert.Equal("The image file exceeds the 20 MiB host limit.", result.Text);
        Assert.False(opened);
    }

    [Fact]
    public async Task Describe_RejectsCredentialPathBeforeOpeningTheClient()
    {
        using var root = new TemporaryWorkspace();
        var opened = false;
        var tool = CreateTool(root, ResourceKind.Document, () =>
        {
            opened = true;
            throw new InvalidOperationException();
        });

        var result = await tool.InvokeAsync(Call(ResourceKind.Document, "~/.ssh/id_rsa"));

        Assert.Equal(ToolResultStatus.Failure, result.Status);
        Assert.Equal("Reading credential paths is not allowed.", result.Text);
        Assert.False(opened);
    }

    [Fact]
    public async Task Describe_DeclinedOutsideReadStopsBeforeOpeningTheClient()
    {
        using var home = new TemporaryHome();
        using var root = new TemporaryWorkspace();
        using var outside = new TemporaryWorkspace();
        var path = Path.Combine(outside.Path, "clip.mp4");
        WriteLargeMedia(path, ResourceKind.Video);
        var workspace = new Workspace(root.Path);
        var prompt = new RecordingApprovalPrompt(ApprovalChoice.Deny);
        var policy = new ApprovalPolicy(ApprovalMode.Default, workspace, new GrantStore(home.Home), prompt);
        var opened = false;
        var describer = new ResourceDescriber(() =>
        {
            opened = true;
            throw new InvalidOperationException();
        }, "system", null, _ => "describe");
        var tool = new DescribeResourceTool(workspace, ResourceKind.Video, describer);
        var executor = new ToolExecutor(
            new ToolCatalog([tool]), new ToolExecutionOptions(ToolExecutionMode.Serial, 1), policy.DecideAsync);
        var call = new ToolCall(
            "1", tool.Definition.Name, JsonSerializer.Serialize(new { path }), ToolInputKind.Json);

        var result = Assert.Single(await executor.ExecuteAsync([call]));

        Assert.Equal(ToolResultStatus.Failure, result.Status);
        Assert.Equal(1, prompt.Count);
        Assert.False(opened);
    }

    [Fact]
    public async Task Describe_RejectsAFileOverTheSelectedUploadLimit()
    {
        using var root = new TemporaryWorkspace();
        using var home = new TemporaryHome();
        WriteLargeMedia(Path.Combine(root.Path, "clip.mp4"), ResourceKind.Video, UploadLimit + 1L);
        var client = new UploadClient(home.Root, UploadLimit);

        var result = await CreateTool(root, ResourceKind.Video, () => client)
            .InvokeAsync(Call(ResourceKind.Video, "clip.mp4"));

        Assert.Equal(ToolResultStatus.Failure, result.Status);
        Assert.Contains("selected model's upload limit", result.Text, StringComparison.Ordinal);
        Assert.Equal(0, client.Uploads);
        Assert.Equal(0, client.Sends);
    }

    [Fact]
    public async Task Describe_RejectsInvalidUtf8AtTheEndOfALargeDocument()
    {
        using var root = new TemporaryWorkspace();
        using var home = new TemporaryHome();
        var path = Path.Combine(root.Path, "notes.txt");
        await using (var stream = File.Create(path))
        {
            var block = Encoding.UTF8.GetBytes(new string('a', 64 * 1024));
            for (var written = 0; written < ResourceFile.MaximumBytes; written += block.Length)
            {
                await stream.WriteAsync(block);
            }

            // A UTF-8 sequence that is incomplete at EOF.
            stream.WriteByte(0xe2);
        }

        var client = new UploadClient(home.Root, UploadLimit);
        var tool = CreateTool(root, ResourceKind.Document, () => client);
        var result = await tool.InvokeAsync(Call(ResourceKind.Document, "notes.txt"));

        Assert.Equal(ToolResultStatus.Failure, result.Status);
        Assert.Contains("not a supported PDF or UTF-8 plain text document", result.Text, StringComparison.Ordinal);
        Assert.Equal(0, client.Uploads);
        Assert.Equal(0, client.Sends);

        await using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write))
        {
            await stream.WriteAsync(new byte[] { 0x82, 0xac });
        }

        var valid = await tool.InvokeAsync(Call(ResourceKind.Document, "notes.txt"));
        Assert.Equal(ToolResultStatus.Success, valid.Status);
        Assert.Equal("text/plain", client.MimeType);
        Assert.Equal(1, client.Uploads);
        Assert.Equal(1, client.Sends);
    }

    [Fact]
    public async Task Describe_UploadFailureStopsInferenceAndOmitsTheRawError()
    {
        using var root = new TemporaryWorkspace();
        using var home = new TemporaryHome();
        WriteLargeMedia(Path.Combine(root.Path, "clip.mp4"), ResourceKind.Video);
        var client = new UploadClient(home.Root, UploadLimit, () => throw new IOException("private-upload-detail"));

        var result = await CreateTool(root, ResourceKind.Video, () => client)
            .InvokeAsync(Call(ResourceKind.Video, "clip.mp4"));

        Assert.Equal(ToolResultStatus.Failure, result.Status);
        Assert.Contains("attachment could not be prepared", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("private-upload-detail", result.Text, StringComparison.Ordinal);
        Assert.Equal(1, client.Uploads);
        Assert.Equal(0, client.Sends);
        Assert.Throws<ObjectDisposedException>(() => client.Content!.OpenRead());
    }

    [Fact]
    public async Task Describe_CancellationDuringUploadPropagatesAndDisposesTheSnapshot()
    {
        using var root = new TemporaryWorkspace();
        using var home = new TemporaryHome();
        using var cancellation = new CancellationTokenSource();
        WriteLargeMedia(Path.Combine(root.Path, "clip.mp4"), ResourceKind.Video);
        var client = new UploadClient(home.Root, UploadLimit, () =>
        {
            cancellation.Cancel();
            throw new IOException("upload stopped after cancellation");
        });

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateTool(root, ResourceKind.Video, () => client)
                .InvokeAsync(Call(ResourceKind.Video, "clip.mp4"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(1, client.Uploads);
        Assert.Equal(0, client.Sends);
        Assert.Throws<ObjectDisposedException>(() => client.Content!.OpenRead());
    }

    private static DescribeResourceTool CreateTool(
        TemporaryWorkspace root, ResourceKind kind, Func<IStreamingMultimodalChatClient> client) =>
        new(new Workspace(root.Path), kind, new ResourceDescriber(client, "system", null, _ => "describe"));

    private static ToolCall Call(ResourceKind kind, string fileName) =>
        new("1", DescribeResourceTool.NameOf(kind), $$"""{"path":"{{fileName}}"}""", ToolInputKind.Json);

    private static void WriteLargeMedia(string path, ResourceKind kind, long length = ResourceFile.MaximumBytes + 1L)
    {
        using var stream = File.Create(path);
        stream.Write(kind switch
        {
            ResourceKind.Image => new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a },
            ResourceKind.Audio => "RIFF0000WAVE"u8,
            ResourceKind.Video => "0000ftypisom"u8,
            ResourceKind.Document => "%PDF-1.7"u8,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        });
        stream.SetLength(length);
    }

    private sealed class UploadClient(string homeDirectory, long maximum, Action? afterUpload = null)
        : IStreamingMultimodalChatClient, IMultimodalFileUploadClient
    {
        private static readonly FileReferenceScope Scope = new(
            "test-files", "test-endpoint", "test-scope", SHA256.HashData("profile"u8).ToImmutableArray());

        private readonly MultimodalFileRequests _requests = new(homeDirectory);

        public int Uploads { get; private set; }
        public int Sends { get; private set; }
        public int InlineSends { get; private set; }
        public MultimodalChatRequest? Request { get; private set; }
        public IAttachmentContent? Content { get; private set; }
        public ContentModality? LimitModality { get; private set; }
        public string? MimeType { get; private set; }
        public long AttachmentLength { get; private set; }

        public MultimodalChatCapabilities Capabilities { get; } = new(
            [new MultimodalContentCapability(ContentModality.Text)],
            [new MultimodalContentCapability(ContentModality.Text)]);

        public long? GetMaximumUploadBytes(ContentModality modality)
        {
            LimitModality = modality;
            return maximum;
        }

        public Task<MultimodalChatResponse> CompleteAsync(
            MultimodalChatRequest request, CancellationToken cancellationToken = default)
        {
            InlineSends++;
            return Task.FromResult(Response());
        }

        public Task<MultimodalChatResponse> CompleteWithUploadAsync(
            MultimodalChatRequest request, IAttachmentContent content, CancellationToken cancellationToken = default)
        {
            Request = request;
            Content = content;
            AttachmentLength = content.Length;
            var block = Assert.IsType<MultimodalMessage>(request.Items[1]).Contents[1];
            var (source, mime) = block switch
            {
                AudioContent audio => (audio.Audio.Source, audio.Audio.MimeType.Value),
                VideoContent video => (video.Video.Source, video.Video.MimeType.Value),
                FileContent file => (file.File.Source, file.File.MimeType.Value),
                _ => throw new InvalidOperationException("Unexpected description content.")
            };
            MimeType = mime;
            var replayable = Assert.IsType<ReplayableStreamMediaSource>(source);
            Assert.Equal(content.Length, replayable.Length);

            var attachment = FileRequestAttachment<string>.Upload(content, Scope, Decode, async (stream, token) =>
            {
                Uploads++;
                await using var reader = await replayable.OpenReadAsync(token);
                var expected = content.ContentHash.ToArray();
                Assert.Equal(expected, await SHA256.HashDataAsync(reader, token));
                Assert.Equal(expected, await SHA256.HashDataAsync(stream, token));
                afterUpload?.Invoke();
                return new FileUploadResult<string>(
                    "file-id", "file-id"u8.ToArray().ToImmutableArray(), DateTimeOffset.UtcNow.AddHours(1));
            });
            return _requests.CompleteAsync<string>([attachment], (references, _) =>
            {
                Sends++;
                Assert.Equal("file-id", Assert.Single(references));
                return Task.FromResult(Response());
            }, cancellationToken);
        }

        public IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
            MultimodalChatRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        private static ValueTask<string?> Decode(ImmutableArray<byte> handle, CancellationToken token) =>
            ValueTask.FromResult<string?>(Encoding.UTF8.GetString(handle.AsSpan()));

        private static MultimodalChatResponse Response() => new(
            [new MultimodalChatCandidate([new MultimodalMessage(MultimodalChatRole.Assistant, [new TextContent("description")])],
                FinishReason.Stop)]);
    }
}
