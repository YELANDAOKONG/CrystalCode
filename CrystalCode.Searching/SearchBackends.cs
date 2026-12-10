using CrystalCode.Plugins.Search.Interfaces;
using CrystalCode.Searching.Bocha;
using CrystalCode.Searching.Exa;
using CrystalCode.Searching.Firecrawl;
using CrystalCode.Searching.Http;
using CrystalCode.Searching.Jina;
using CrystalCode.Searching.Parallel;
using CrystalCode.Searching.Perplexity;
using CrystalCode.Searching.Tavily;

namespace CrystalCode.Searching;

/// <summary>Creates the built-in search adapters in default selection and fallback order.</summary>
public static class SearchBackends
{
    public static IReadOnlyList<IPluginSearchBackend> Create() =>
        Create(SearchHttp.SharedClient, Environment.GetEnvironmentVariable);

    internal static IReadOnlyList<IPluginSearchBackend> Create(
        HttpClient client,
        Func<string, string?> environment)
    {
        var http = new SearchHttp(client, environment);
        return
        [
            new ParallelSearchBackend(http),
            new ExaSearchBackend(http),
            new TavilySearchBackend(http),
            new BochaSearchBackend(http),
            new PerplexitySearchBackend(http),
            new JinaSearchBackend(http),
            new FirecrawlSearchBackend(http)
        ];
    }
}
