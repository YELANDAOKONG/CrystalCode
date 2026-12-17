using Crystal.Chat;

using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionArchiveTests
{
    [Fact]
    public void RecallRequiresTheOriginalLastMessageAndPreservesSnapshots()
    {
        var archive = new SessionArchive();
        var first = new ChatMessage(ChatRole.User, "same");
        var last = new ChatMessage(ChatRole.User, "same");
        archive.Commit([new ChatMessage(ChatRole.System, "instructions"), first, last]);
        var snapshot = archive.Snapshot();

        Assert.False(archive.TryRemoveLast(first));
        Assert.True(archive.TryRemoveLast(last));
        Assert.Same(first, Assert.Single(archive.Snapshot()));
        Assert.Same(last, snapshot[1]);
    }
}
