using Xunit;

using Crystal.Chat;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Transcripts;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionContentCodecTests
{
    [Fact]
    public void DecodeLegacy_SeparatesTrustedAttachmentsFromLiteralTextInOrder()
    {
        var image = AttachmentMarkerText.Tag(ResourceKind.Image, 1);
        var audio = AttachmentMarkerText.Tag(ResourceKind.Audio, 1);
        var video = AttachmentMarkerText.Tag(ResourceKind.Video, 2);
        var document = AttachmentMarkerText.Tag(ResourceKind.Document, 3);

        var parts = SessionContentCodec.DecodeLegacy(
            $"typed [Image #1] {image} then {audio}{video} compare {document} end");

        Assert.Equal<SessionContentPart>(
            [
                new SessionTextPart("typed [Image #1] "),
                new SessionAttachmentPart(ResourceKind.Image, 1),
                new SessionTextPart(" then "),
                new SessionAttachmentPart(ResourceKind.Audio, 1),
                new SessionAttachmentPart(ResourceKind.Video, 2),
                new SessionTextPart(" compare "),
                new SessionAttachmentPart(ResourceKind.Document, 3),
                new SessionTextPart(" end")
            ],
            parts);
    }

    [Fact]
    public void DecodeLegacy_RecoversUntaggedImagesOnlyFromKnownSavedNumbers()
    {
        var imported = AttachmentMarkerText.TagLegacy(
            [new ChatMessage(ChatRole.User, "keep [Image #1], leave [Image #2] and [Audio #1] as text")],
            new HashSet<int> { 1 });
        var message = Assert.IsType<ChatMessage>(Assert.Single(imported));

        var parts = SessionContentCodec.DecodeLegacy(message.Text);

        Assert.Equal<SessionContentPart>(
            [
                new SessionTextPart("keep "),
                new SessionAttachmentPart(ResourceKind.Image, 1),
                new SessionTextPart(", leave [Image #2] and [Audio #1] as text")
            ],
            parts);
    }

    [Fact]
    public void DecodeLegacy_RetainsTheDisplayLabelOfARepeatedResourceMarker()
    {
        var tagged = AttachmentMarkerText.Tag(ResourceKind.Audio, 3);

        var parts = SessionContentCodec.DecodeLegacy($"{tagged} again {tagged}");

        Assert.Equal<SessionContentPart>(
            [new SessionAttachmentPart(ResourceKind.Audio, 3), new SessionTextPart(" again [Audio #3]")],
            parts);
    }

    [Fact]
    public void CompatibilityText_DoesNotBindAMarkerSplitAcrossLiteralParts()
    {
        var content = new SessionContent(
            [new SessionTextPart($"{AttachmentMarkerText.Prefix}[Im"), new SessionTextPart("age #1]")]);

        Assert.Equal("[Image #1]", content.ToLegacyText());
        Assert.Empty(AttachmentMarkerText.Matches(content.ToLegacyText()));
        Assert.Equal($"{AttachmentMarkerText.Prefix}[Image #1]", content.Text);
    }

    [Fact]
    public void DecodeLegacy_KeepsAttachmentOnlyMessages()
    {
        var tagged = AttachmentMarkerText.Tag(ResourceKind.Document, 8);

        var parts = SessionContentCodec.DecodeLegacy(tagged);

        Assert.Equal(new SessionAttachmentPart(ResourceKind.Document, 8), Assert.Single(parts));
    }
}
