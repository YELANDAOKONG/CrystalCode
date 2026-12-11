using Crystal.Chat;

using CrystalCode.Display.Composer;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Terminal;

using Xunit;

namespace CrystalCode.Tests.Terminal;

public sealed class ComposerContentTests
{
    [Fact]
    public void LegacyTranscript_ReplaysAllAttachmentKindsAndRestoresTheirPositions()
    {
        var tagged = "see " + AttachmentMarkerText.Tag(ResourceKind.Image, 7)
            + AttachmentMarkerText.Tag(ResourceKind.Audio, 3) + " then "
            + AttachmentMarkerText.Tag(ResourceKind.Video, 4)
            + AttachmentMarkerText.Tag(ResourceKind.Document, 5) + " [Image #7]";
        var message = new ChatMessage(ChatRole.User, tagged);
        var content = SessionContent.FromMessage(message);
        var buffer = new ComposerBuffer();
        buffer.Replace(ComposerContent.ToDraft(content));

        Assert.Equal("see  then  [Image #7]", buffer.Text);
        Assert.Equal(content.Parts.AsEnumerable(), ComposerContent.ToSession(buffer.Draft).Parts.AsEnumerable());
        Assert.Equal("see [Image #7][Audio #3] then [Video #4][Document #5] [Image #7]",
            Assert.Single(TranscriptReplay.Lines([message])).Text);
    }
}
