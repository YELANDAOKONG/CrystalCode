using CrystalCode.Engine.Launch;
using CrystalCode.Searching.Interfaces;
using CrystalCode.Searching.Providers;

namespace CrystalCode.Launch;

internal static class HostLaunch
{
    public static SessionLaunchRequest WithBuiltInSearch(SessionLaunchRequest request) =>
        request with { CreateSearchBackends = CreateSearchBackends };

    private static IReadOnlyList<IWebSearchBackend> CreateSearchBackends()
    {
        var providers = new SearchProviders();
        return
        [
            providers.CreateParallel(),
            providers.CreateExa(),
            providers.CreateTavily(),
            providers.CreateBocha(),
            providers.CreatePerplexity(),
            providers.CreateJina(),
            providers.CreateFirecrawl()
        ];
    }
}
