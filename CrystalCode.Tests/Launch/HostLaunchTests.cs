using CrystalCode.Engine.Launch;
using CrystalCode.Launch;

using Xunit;

namespace CrystalCode.Tests.Launch;

public sealed class HostLaunchTests
{
    [Fact]
    public void WithBuiltInSearch_SuppliesTheDefaultAndFallbackOrder()
    {
        var request = HostLaunch.WithBuiltInSearch(new SessionLaunchRequest(new(), Environment.CurrentDirectory));

        Assert.NotNull(request.CreateSearchBackends);
        var backends = request.CreateSearchBackends();
        Assert.Equal(
            ["parallel", "exa", "tavily", "bocha", "perplexity", "jina", "firecrawl"],
            backends.Select(backend => backend.Name));
        Assert.False(backends[0].RequiresKey);
        Assert.Equal(backends.Count, backends.Select(backend => backend.GetType()).Distinct().Count());
    }
}
