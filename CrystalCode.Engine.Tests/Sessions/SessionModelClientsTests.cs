using Crystal.Chat;

using CrystalCode.Engine.Sessions;

using Xunit;

namespace CrystalCode.Engine.Tests.Sessions;

public sealed class SessionModelClientsTests
{
    [Fact]
    public void SharedClientSurvivesUntilItsLastRoleIsReleased()
    {
        var shared = new CountingClient();
        var replacement = new CountingClient();
        using (var clients = new SessionModelClients(shared, null))
        {
            clients.SetExtended(shared, "review");
            clients.SetCompaction(shared, "summary");
            clients.ReplaceWork(replacement, null);
            clients.SetExtended(null, null);
            Assert.True(clients.HasCompaction("summary"));
            Assert.Equal(0, shared.Disposals);

            clients.SetCompaction(replacement, "new");
            Assert.Equal(1, shared.Disposals);
            Assert.Equal(0, replacement.Disposals);
        }

        Assert.Equal(1, shared.Disposals);
        Assert.Equal(1, replacement.Disposals);
    }

    private sealed class CountingClient : IStreamingChatClient, IDisposable
    {
        public int Disposals { get; private set; }

        public void Dispose() => Disposals++;

        public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<ChatStreamEvent> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
