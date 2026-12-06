using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools.Resources;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Resources;

public sealed class DescribeResourceToolTests
{
    private static readonly byte[] Mp4 =
    [
        0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70, 0x69, 0x73, 0x6F, 0x6D, 0x00, 0x00, 0x02, 0x00
    ];

    [Fact]
    public async Task InvokeAsync_SendsTheSystemTextQuestionAndVideo()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllBytes(Path.Combine(root.Path, "clip.mp4"), Mp4);
        var client = new ScriptedVideoClient("a button turns green");
        var reasoning = new ReasoningOptions(ReasoningMode.Enabled, ReasoningEffort.Low);
        var tool = new DescribeResourceTool(
            new Workspace(root.Path),
            ResourceKind.Video,
            new ResourceDescriber(() => client, "You describe one video.", reasoning, question => "Question: " + question));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", DescribeResourceTool.VideoToolName, """{"path":"clip.mp4","question":"what changes"}"""));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Equal("a button turns green", output.Text);
        var request = Assert.IsType<MultimodalChatRequest>(client.Request);
        Assert.Empty(request.Tools);
        Assert.Equal(reasoning, request.Reasoning);
        var system = Assert.IsType<MultimodalMessage>(request.Items[0]);
        Assert.Equal(MultimodalChatRole.System, system.Role);
        var user = Assert.IsType<MultimodalMessage>(request.Items[1]);
        Assert.Equal("Question: what changes", Assert.IsType<TextContent>(user.Contents[0]).Text);
        var video = Assert.IsType<VideoContent>(user.Contents[1]);
        Assert.Equal("video/mp4", video.Video.MimeType.Value);
        Assert.True(Assert.IsType<InlineMediaSource>(video.Video.Source).Data.Span.SequenceEqual(Mp4));
    }

    [Fact]
    public async Task InvokeAsync_SendsAudioAsAudioContent()
    {
        using var root = new TemporaryWorkspace();
        byte[] wav = [.. "RIFF"u8, 0x24, 0, 0, 0, .. "WAVEfmt "u8];
        File.WriteAllBytes(Path.Combine(root.Path, "call.wav"), wav);
        var client = new ScriptedVideoClient("a person says hello");
        var tool = new DescribeResourceTool(
            new Workspace(root.Path),
            ResourceKind.Audio,
            new ResourceDescriber(() => client, "You describe one audio file.", reasoning: null, question => question ?? "Describe this audio."));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", DescribeResourceTool.AudioToolName, """{"path":"call.wav"}"""));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        Assert.Equal("a person says hello", output.Text);
        var user = Assert.IsType<MultimodalMessage>(Assert.IsType<MultimodalChatRequest>(client.Request).Items[1]);
        var audio = Assert.IsType<AudioContent>(user.Contents[1]);
        Assert.Equal("audio/wav", audio.Audio.MimeType.Value);
    }

    [Fact]
    public async Task InvokeAsync_SendsAPdfAsAFileWithItsName()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllBytes(Path.Combine(root.Path, "spec.pdf"), [.. "%PDF-1.7\n"u8, 0x25, 0xe2, 0xe3]);
        var client = new ScriptedVideoClient("a two page specification");
        var tool = new DescribeResourceTool(
            new Workspace(root.Path),
            ResourceKind.Document,
            new ResourceDescriber(() => client, "You describe one document.", reasoning: null, question => question ?? "Describe this document."));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", DescribeResourceTool.DocumentToolName, """{"path":"spec.pdf"}"""));

        Assert.Equal(ToolResultStatus.Success, output.Status);
        var user = Assert.IsType<MultimodalMessage>(Assert.IsType<MultimodalChatRequest>(client.Request).Items[1]);
        var file = Assert.IsType<FileContent>(user.Contents[1]);
        Assert.Equal("application/pdf", file.File.MimeType.Value);
        Assert.Equal("spec.pdf", file.File.FileName);
    }

    [Fact]
    public async Task InvokeAsync_SendsPlainTextAsATextFileAndRejectsBinary()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(root.Path, "notes.md"), "# Notes\nbody\n");
        File.WriteAllBytes(Path.Combine(root.Path, "blob.bin"), [0x00, 0x01, 0x02, 0xff]);
        var client = new ScriptedVideoClient("notes");
        var tool = new DescribeResourceTool(
            new Workspace(root.Path),
            ResourceKind.Document,
            new ResourceDescriber(() => client, "system", reasoning: null, question => question ?? string.Empty));

        var ok = await tool.InvokeAsync(
            JsonToolCall("1", DescribeResourceTool.DocumentToolName, """{"path":"notes.md"}"""));
        var rejected = await tool.InvokeAsync(
            JsonToolCall("2", DescribeResourceTool.DocumentToolName, """{"path":"blob.bin"}"""));

        Assert.Equal(ToolResultStatus.Success, ok.Status);
        var user = Assert.IsType<MultimodalMessage>(Assert.IsType<MultimodalChatRequest>(client.Request).Items[1]);
        Assert.Equal("text/plain", Assert.IsType<FileContent>(user.Contents[1]).File.MimeType.Value);
        Assert.Equal(ToolResultStatus.Failure, rejected.Status);
        Assert.Equal("The file is not a supported PDF or UTF-8 plain text document.", rejected.Text);
    }

    [Fact]
    public async Task InvokeAsync_RejectsAVideoPassedToTheAudioTool()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllBytes(Path.Combine(root.Path, "clip.mp4"), Mp4);
        var tool = new DescribeResourceTool(
            new Workspace(root.Path),
            ResourceKind.Audio,
            new ResourceDescriber(
                () => throw new InvalidOperationException("must not be called"),
                "system",
                reasoning: null,
                question => question ?? string.Empty));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", DescribeResourceTool.AudioToolName, """{"path":"clip.mp4"}"""));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Equal("The file is not a supported WAV, MP3, AIFF, AAC, OGG, FLAC, or M4A audio.", output.Text);
    }

    [Fact]
    public async Task InvokeAsync_RejectsAFileThatIsNotAVideoWithoutCallingTheModel()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(root.Path, "notes.txt"), "not a video");
        var tool = new DescribeResourceTool(
            new Workspace(root.Path),
            ResourceKind.Video,
            new ResourceDescriber(
                () => throw new InvalidOperationException("must not be called"),
                "system",
                reasoning: null,
                question => question ?? string.Empty));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", DescribeResourceTool.VideoToolName, """{"path":"notes.txt"}"""));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Contains("not a supported", output.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvokeAsync_RejectsAVideoOverTheHostLimit()
    {
        using var root = new TemporaryWorkspace();
        var path = Path.Combine(root.Path, "big.mp4");
        using (var stream = File.Create(path))
        {
            stream.Write(Mp4);
            stream.SetLength(ResourceFile.MaximumBytes + 1);
        }

        var client = new ScriptedVideoClient("must not send");
        var tool = new DescribeResourceTool(
            new Workspace(root.Path),
            ResourceKind.Video,
            new ResourceDescriber(
                () => client,
                "system",
                reasoning: null,
                question => question ?? string.Empty));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", DescribeResourceTool.VideoToolName, """{"path":"big.mp4"}"""));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Equal("The video file exceeds the 20 MiB host limit.", output.Text);
        Assert.Null(client.Request);
    }

    [Fact]
    public async Task InvokeAsync_FailsWhenTheVideoModelReturnsNoText()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllBytes(Path.Combine(root.Path, "clip.mp4"), Mp4);
        var tool = new DescribeResourceTool(
            new Workspace(root.Path),
            ResourceKind.Video,
            new ResourceDescriber(
                () => new ScriptedVideoClient(string.Empty),
                "system",
                reasoning: null,
                question => question ?? string.Empty));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", DescribeResourceTool.VideoToolName, """{"path":"clip.mp4"}"""));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Equal("The video model returned no description.", output.Text);
    }

    [Fact]
    public async Task InvokeAsync_ReportsAProviderFailureWithoutThrowing()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllBytes(Path.Combine(root.Path, "clip.mp4"), Mp4);
        var tool = new DescribeResourceTool(
            new Workspace(root.Path),
            ResourceKind.Video,
            new ResourceDescriber(
                () => throw new InvalidOperationException("missing credential"),
                "system",
                reasoning: null,
                question => question ?? string.Empty));

        var output = await tool.InvokeAsync(
            JsonToolCall("1", DescribeResourceTool.VideoToolName, """{"path":"clip.mp4"}"""));

        Assert.Equal(ToolResultStatus.Failure, output.Status);
        Assert.Equal("The video model failed: missing credential", output.Text);
    }

    private sealed class ScriptedVideoClient : IStreamingMultimodalChatClient
    {
        private readonly string _reply;

        public ScriptedVideoClient(string reply)
        {
            _reply = reply;
        }

        public MultimodalChatRequest? Request { get; private set; }

        public MultimodalChatCapabilities Capabilities { get; } = new(
            [new MultimodalContentCapability(ContentModality.Text)],
            [new MultimodalContentCapability(ContentModality.Text)]);

        public Task<MultimodalChatResponse> CompleteAsync(
            MultimodalChatRequest request,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new MultimodalChatResponse(
            [
                new MultimodalChatCandidate(
                    [
                        new MultimodalMessage(
                            MultimodalChatRole.Assistant,
                            [new TextContent(_reply)])
                    ],
                    FinishReason.Stop)
            ]));
        }

        public IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
            MultimodalChatRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
