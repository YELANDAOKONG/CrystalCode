using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Resources;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Resources;

public sealed class ViewResourceToolTests
{
    private static readonly byte[] Png =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A
    ];

    [Fact]
    public void ForSession_RequiresTheImageFlagAndAnAdapterThatAcceptsInlineImages()
    {
        using var root = new TemporaryWorkspace();
        var workspace = new Workspace(root.Path);
        var textInput = new MultimodalContentCapability(ContentModality.Text);
        var inline = new MultimodalChatCapabilities(
            [textInput, new MultimodalContentCapability(ContentModality.Image, [MediaSourceKind.Inline])],
            [textInput], supportsTools: true);
        var uriOnly = new MultimodalChatCapabilities(
            [textInput, new MultimodalContentCapability(ContentModality.Image, [MediaSourceKind.Uri])],
            [textInput], supportsTools: true);

        var imageModel = new ModelSettings(200_000, imageInput: true);
        Assert.Empty(ViewResourceTool.ForSession(workspace, new ModelSettings(200_000), inline));
        Assert.Empty(ViewResourceTool.ForSession(workspace, imageModel, uriOnly));
        var tool = Assert.Single(ViewResourceTool.ForSession(workspace, imageModel, inline));
        Assert.Equal(ViewResourceTool.ImageToolName, tool.Definition.Name);
    }

    [Fact]
    public async Task InvokeAsync_ReturnsTheImageBytes()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllBytes(Path.Combine(root.Path, "shot.png"), Png);
        var tool = new ViewResourceTool(new Workspace(root.Path), ResourceKind.Image);

        var output = await tool.InvokeAsync(
            JsonMultimodalToolCall("1", ViewResourceTool.ImageToolName, """{"path":"shot.png"}"""));

        Assert.Equal(MultimodalToolResultStatus.Success, output.Status);
        Assert.Equal("Image loaded.", Assert.IsType<TextContent>(output.Contents[0]).Text);
        var image = Assert.IsType<ImageContent>(output.Contents[1]);
        var source = Assert.IsType<InlineMediaSource>(image.Image.Source);
        Assert.True(source.Data.Span.SequenceEqual(Png));
    }

    [Fact]
    public async Task InvokeAsync_RejectsAFileThatIsNotAnImage()
    {
        using var root = new TemporaryWorkspace();
        File.WriteAllText(Path.Combine(root.Path, "notes.txt"), "hello");
        var tool = new ViewResourceTool(new Workspace(root.Path), ResourceKind.Image);

        var output = await tool.InvokeAsync(
            JsonMultimodalToolCall("1", ViewResourceTool.ImageToolName, """{"path":"notes.txt"}"""));

        Assert.Equal(MultimodalToolResultStatus.Failure, output.Status);
        Assert.Contains(
            "not a supported",
            Assert.IsType<TextContent>(output.Contents[0]).Text,
            StringComparison.Ordinal);
    }
}
