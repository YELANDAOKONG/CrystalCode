using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools.Resources;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionResourcesTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];

    [Fact]
    public void ClipboardReservationBetweenToolReservationAndInsertionUsesDistinctNumber()
    {
        var session = new SessionResources();
        var turn = new TurnResources(session, new Dictionary<int, ImageAttachment>(), ResourceTrimSettings.Default, true);
        var tool = turn.ReserveImageNumber();
        var clipboard = session.ReserveImageNumber();
        session.AddImage(new ImageAttachment(clipboard, "image/png", Png));
        turn.AddImage(new ImageAttachment(tool, "image/png", Png));

        Assert.Equal(2, clipboard);
        Assert.Equal([1, 2], session.ImageSnapshot().Keys.Order());
    }

    [Fact]
    public void MixedDraftTransfersAtomicallyAndRestoresBothKindsOnRecall()
    {
        var session = new SessionResources();
        var image = session.ReserveImageNumber();
        session.AddImage(new ImageAttachment(image, "image/png", Png));
        session.StageImage(image, "first");
        var bytes = "RIFF0000WAVE"u8.ToArray();
        var audio = ResourceFile.FromBytes(ResourceKind.Audio, bytes, "sample.wav");
        Assert.True(session.TryAdd(ResourceKind.Audio, audio, "first", bytes.Length, out var number));
        var content = new SessionContent([
            new SessionAttachmentPart(ResourceKind.Image, image),
            new SessionAttachmentPart(ResourceKind.Audio, number)
        ]);

        Assert.False(session.TryTransferDraftAttachments(content, "first", "second", [content]));
        Assert.True(session.TryTransferDraftAttachments(content, "first", "second", []));
        session.Commit(session.Take(content, false));
        Assert.True(session.Holds(content));
        session.RestoreDraft(content, "second");
        Assert.False(session.TryTransferDraftAttachments(content, "first", "third", []));
        Assert.True(session.TryTransferDraftAttachments(content, "second", "third", []));
    }
}
