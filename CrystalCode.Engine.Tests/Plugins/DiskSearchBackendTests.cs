using CrystalCode.Engine.Plugins.Disk;
using CrystalCode.Plugins.Search;
using CrystalCode.Plugins.Search.Interfaces;
using CrystalCode.Searching;

using Xunit;

namespace CrystalCode.Engine.Tests.Plugins;

public sealed class DiskSearchBackendTests
{
    [Fact]
    public async Task Search_PassesTheQueryAndKeyToThePlugin()
    {
        var plugin = new FakeBackend((request, key) => Task.FromResult($"{request.Query}|{request.NumResults}|{request.Effort}|{request.MaxCharacters}|{key}"));
        var backend = new DiskSearchBackend("demo", plugin);

        var text = await backend.SearchAsync(new SearchRequest("cats", 3, "fast", 200), "secret", CancellationToken.None);

        Assert.Equal("cats|3|fast|200|secret", text);
        Assert.Equal("demo-search", backend.Name);
        Assert.Equal("Demo Search", backend.Title);
        Assert.True(backend.RequiresKey);
        Assert.Equal("DEMO_KEY", backend.KeyVariable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_KeepsThePluginMessageAndFallbackFlag(bool canFallBack)
    {
        var plugin = new FakeBackend((_, _) => throw new PluginSearchException("rate limited", canFallBack));
        var backend = new DiskSearchBackend("demo", plugin);

        var failure = await Assert.ThrowsAsync<SearchException>(
            () => backend.SearchAsync(new SearchRequest("cats", 3, "auto", null), null, CancellationToken.None));

        Assert.Equal("rate limited", failure.Message);
        Assert.Equal(canFallBack, failure.CanFallBack);
    }

    [Fact]
    public async Task Search_HidesTheMessageOfAnUnexpectedException()
    {
        var plugin = new FakeBackend((_, key) => throw new InvalidOperationException("key " + key));
        var backend = new DiskSearchBackend("demo", plugin);

        var failure = await Assert.ThrowsAsync<SearchException>(
            () => backend.SearchAsync(new SearchRequest("cats", 3, "auto", null), "secret", CancellationToken.None));

        Assert.Equal("Plugin 'demo' failed to search.", failure.Message);
        Assert.False(failure.CanFallBack);
    }

    private sealed class FakeBackend(Func<PluginSearchRequest, string?, Task<string>> search) : IPluginSearchBackend
    {
        public string Name => "demo-search";

        public string Title => "Demo Search";

        public bool RequiresKey => true;

        public string? KeyVariable => "DEMO_KEY";

        public Task<string> SearchAsync(PluginSearchRequest request, string? apiKey, CancellationToken cancellationToken) =>
            search(request, apiKey);
    }
}
