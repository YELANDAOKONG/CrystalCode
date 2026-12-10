using CrystalCode.Searching.Interfaces;
using CrystalCode.Searching.Providers.Bocha;
using CrystalCode.Searching.Providers.Exa;
using CrystalCode.Searching.Providers.Firecrawl;
using CrystalCode.Searching.Providers.Http;
using CrystalCode.Searching.Providers.Jina;
using CrystalCode.Searching.Providers.Parallel;
using CrystalCode.Searching.Providers.Perplexity;
using CrystalCode.Searching.Providers.Tavily;

namespace CrystalCode.Searching.Providers;

/// <summary>Creates individual search adapters using a shared HTTP transport.</summary>
public sealed class SearchProviders
{
    private readonly SearchHttp _http;

    public SearchProviders()
        : this(SearchHttp.SharedClient, Environment.GetEnvironmentVariable)
    {
    }

    internal SearchProviders(HttpClient client, Func<string, string?> environment)
    {
        _http = new SearchHttp(client, environment);
    }

    public IWebSearchBackend CreateBocha() => new BochaSearchBackend(_http);

    public IWebSearchBackend CreateExa() => new ExaSearchBackend(_http);

    public IWebSearchBackend CreateFirecrawl() => new FirecrawlSearchBackend(_http);

    public IWebSearchBackend CreateJina() => new JinaSearchBackend(_http);

    public IWebSearchBackend CreateParallel() => new ParallelSearchBackend(_http);

    public IWebSearchBackend CreatePerplexity() => new PerplexitySearchBackend(_http);

    public IWebSearchBackend CreateTavily() => new TavilySearchBackend(_http);
}
