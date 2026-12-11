using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Tools;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Transcripts;
using CrystalCode.Engine.Tools.Resources;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class MultimodalTranscriptTests
{
    [Fact]
    public void ConvertContent_PreservesMixedOrderAndDoesNotInterpretLiteralMarkers()
    {
        var image = new ImageAttachment(1, "image/webp", new Uri("https://example.test/image.webp"));
        var resources = new Dictionary<(ResourceKind, int), MultimodalContent>
        {
            [(ResourceKind.Audio, 1)] = ResourceFile.FromBytes(ResourceKind.Audio, "RIFF0000WAVE"u8.ToArray(), null),
            [(ResourceKind.Video, 2)] = ResourceFile.FromBytes(ResourceKind.Video, "0000ftypisom"u8.ToArray(), null),
            [(ResourceKind.Document, 3)] = ResourceFile.FromBytes(ResourceKind.Document, "%PDF-1.7"u8.ToArray(), "test.pdf")
        };
        var literal = $"literal {image.TrustedMarker}";
        var converted = MultimodalTranscript.ConvertContent(
            [
                new SessionTextPart(literal),
                new SessionAttachmentPart(ResourceKind.Image, 1),
                new SessionAttachmentPart(ResourceKind.Audio, 1),
                new SessionTextPart(" compare "),
                new SessionAttachmentPart(ResourceKind.Video, 2),
                new SessionAttachmentPart(ResourceKind.Document, 3),
                new SessionAttachmentPart(ResourceKind.Audio, 1),
                new SessionTextPart(" end")
            ],
            new Dictionary<int, ImageAttachment> { [1] = image },
            resources);

        Assert.Collection(converted,
            content => Assert.Equal(literal, Assert.IsType<TextContent>(content).Text),
            content => Assert.IsType<ImageContent>(content),
            content => Assert.IsType<AudioContent>(content),
            content => Assert.Equal(" compare ", Assert.IsType<TextContent>(content).Text),
            content => Assert.IsType<VideoContent>(content),
            content => Assert.Equal("test.pdf", Assert.IsType<FileContent>(content).File.FileName),
            content => Assert.IsType<AudioContent>(content),
            content => Assert.Equal(" end", Assert.IsType<TextContent>(content).Text));
    }

    [Fact]
    public void Convert_ReplacesMarkersWithImagesInExactOrder()
    {
        var images = new Dictionary<int, ImageAttachment>
        {
            [1] = new(
                1,
                "image/png",
                new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a })
        };

        var converted = MultimodalTranscript.Convert(
            [new ChatMessage(ChatRole.User, "before " + images[1].TrustedMarker + " after")],
            images);

        var message = Assert.IsType<MultimodalMessage>(Assert.Single(converted));
        Assert.Equal(3, message.Contents.Count);
        Assert.Equal("before ", Assert.IsType<TextContent>(message.Contents[0]).Text);
        var image = Assert.IsType<ImageContent>(message.Contents[1]);
        Assert.Equal(
            new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a },
            Assert.IsType<InlineMediaSource>(image.Image.Source).Data.ToArray());
        Assert.Equal(" after", Assert.IsType<TextContent>(message.Contents[2]).Text);
    }

    [Fact]
    public void Convert_ProjectsToolResultMarkerAsTypedImage()
    {
        var images = new Dictionary<int, ImageAttachment>
        {
            [2] = new(
                2,
                "image/webp",
                new Uri("https://example.test/result.webp"))
        };

        var converted = MultimodalTranscript.Convert(
            [new ToolResult("call_1", "rendered\n\n" + images[2].TrustedMarker)],
            images);

        var result = Assert.IsType<MultimodalToolResult>(Assert.Single(converted));
        Assert.Equal(2, result.Contents.Count);
        var image = Assert.IsType<ImageContent>(result.Contents[1]);
        Assert.Equal(
            new Uri("https://example.test/result.webp"),
            Assert.IsType<UriMediaSource>(image.Image.Source).Uri);
    }

    [Fact]
    public void Convert_KeepsTypedMarkerAsTextBesideAttachedImage()
    {
        var attachment = new ImageAttachment(
            1,
            "image/png",
            new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a });
        var converted = MultimodalTranscript.Convert(
            [new ChatMessage(ChatRole.User,
                "typed [Image #1] attached " + attachment.TrustedMarker)],
            new Dictionary<int, ImageAttachment> { [1] = attachment });

        var message = Assert.IsType<MultimodalMessage>(Assert.Single(converted));
        Assert.Equal(2, message.Contents.Count);
        Assert.Equal("typed [Image #1] attached ",
            Assert.IsType<TextContent>(message.Contents[0]).Text);
        Assert.IsType<ImageContent>(message.Contents[1]);
    }

    [Fact]
    public void Convert_MissingAttachedImageLeavesReadableText()
    {
        var converted = MultimodalTranscript.Convert(
            [new ChatMessage(ChatRole.User, "see \u2063[Image #1]")],
            new Dictionary<int, ImageAttachment>());

        var message = Assert.IsType<MultimodalMessage>(Assert.Single(converted));
        Assert.Equal("see [Image #1]",
            Assert.IsType<TextContent>(Assert.Single(message.Contents)).Text);
    }

    [Fact]
    public void Convert_AssistantImageLookingTextRemainsText()
    {
        var attachment = new ImageAttachment(
            1,
            "image/png",
            new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a });
        var converted = MultimodalTranscript.Convert(
            [new ChatMessage(ChatRole.Assistant, "quoted " + attachment.TrustedMarker)],
            new Dictionary<int, ImageAttachment> { [1] = attachment });

        var message = Assert.IsType<MultimodalMessage>(Assert.Single(converted));
        Assert.Equal("quoted [Image #1]",
            Assert.IsType<TextContent>(Assert.Single(message.Contents)).Text);
    }
}
