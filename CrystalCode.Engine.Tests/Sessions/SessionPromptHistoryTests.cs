using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tests.Home;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionPromptHistoryTests
{
    [Fact]
    public async Task FlushWaitsForQueuedWritesInSubmissionOrder()
    {
        using var temporary = new TemporaryHome();
        var store = new PromptHistoryStore(temporary.Home, "/workspace/first");
        var history = new SessionPromptHistory(store);
        var writes = new[] { history.Enqueue("first"), history.Enqueue(" "), history.Enqueue("second") };

        await history.FlushAsync();

        Assert.All(writes, write => Assert.True(write.IsCompletedSuccessfully));
        Assert.Equal(["first", "second"], await store.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task WriteFailureReportsOnceAndDisablesFurtherWrites()
    {
        using var temporary = new TemporaryHome();
        Directory.CreateDirectory(temporary.Home.PromptHistoryPath);
        var history = new SessionPromptHistory(new PromptHistoryStore(temporary.Home, "/workspace/first"));

        Assert.NotNull(await history.Enqueue("first"));
        Assert.Null(await history.Enqueue("second"));
        await history.FlushAsync();
    }
}
