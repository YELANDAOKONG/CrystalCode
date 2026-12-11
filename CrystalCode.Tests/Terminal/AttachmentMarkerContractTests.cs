using CrystalCode.Engine.Configuration;
using CrystalCode.Display.Composer;
using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class AttachmentMarkerContractTests
{
    [Fact]
    public void Prefix_MatchesTheComposerSubmissionPrefix()
    {
        // The engine owns the encoding; the composer cannot reference it, so
        // the two constants are kept equal by this test.
        Assert.Equal(AttachmentMarkerText.Prefix, ComposerBuffer.AttachmentMarkerPrefix);
    }

    [Fact]
    public void NumberedAttachmentsRoundTripThroughOneParser()
    {
        var image = AttachmentMarkerText.Tag(ResourceKind.Image, 7);
        var audio = AttachmentMarkerText.Tag(ResourceKind.Audio, 3);
        var video = AttachmentMarkerText.Tag(ResourceKind.Video, 4);
        var document = AttachmentMarkerText.Tag(ResourceKind.Document, 5);
        var submitted = string.Join(" ", image, audio, video, document);
        var buffer = new ComposerBuffer();

        buffer.ReplaceSubmitted(submitted);

        Assert.Equal("[Image #7] [Audio #3] [Video #4] [Document #5]", buffer.Text);
        Assert.Equal(buffer.Text, AttachmentMarkerText.Display(submitted));
        Assert.Equal(submitted, buffer.SubmissionText);
        Assert.Equal(
            [(ResourceKind.Image, 7), (ResourceKind.Audio, 3), (ResourceKind.Video, 4), (ResourceKind.Document, 5)],
            AttachmentMarkerText.Matches(submitted).Select(marker => (marker.Kind, marker.Number)));
        Assert.Empty(AttachmentMarkerText.Matches(buffer.Text));
    }
}
