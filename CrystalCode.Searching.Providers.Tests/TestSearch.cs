using System.Text.Json;

using CrystalCode.Searching;
using CrystalCode.Searching.Interfaces;

namespace CrystalCode.Searching.Providers.Tests;

internal static class TestSearch
{
    public static async Task<string> RunAsync(
        FakeHttpMessageHandler handler,
        string providerName = "parallel",
        SearchRequest? request = null,
        string? apiKey = "test-key",
        Func<string, string?>? environment = null)
    {
        using var http = new HttpClient(handler, disposeHandler: false);
        var providers = new SearchProviders(http, environment ?? TestEnvironment.Empty);
        var backend = CreateBackend(providers, providerName);
        return await backend.SearchAsync(request ?? new SearchRequest("crystal", 8, "auto", null),
            apiKey, CancellationToken.None);
    }

    public static IWebSearchBackend CreateBackend(SearchProviders providers, string name) => name switch
    {
        "bocha" => providers.CreateBocha(),
        "exa" => providers.CreateExa(),
        "firecrawl" => providers.CreateFirecrawl(),
        "jina" => providers.CreateJina(),
        "parallel" => providers.CreateParallel(),
        "perplexity" => providers.CreatePerplexity(),
        "tavily" => providers.CreateTavily(),
        _ => throw new ArgumentException($"Unknown test provider '{name}'.", nameof(name))
    };

    public static string EmptyResponse(string provider) => provider switch
    {
        "bocha" => """{"code":200,"data":{"webPages":{"value":[]}}}""",
        "firecrawl" => """{"success":true,"data":{"web":[]}}""",
        "perplexity" or "tavily" => """{"results":[]}""",
        "exa" or "jina" or "parallel" => """{"result":{"content":[]}}""",
        _ => throw new ArgumentException($"Unknown test provider '{provider}'.", nameof(provider))
    };

    public static async Task<JsonDocument> ReadRequestAsync(
        string provider,
        int numResults = 5,
        string effort = "auto")
    {
        using var handler = new FakeHttpMessageHandler().Respond(EmptyResponse(provider));
        await RunAsync(handler, provider, new SearchRequest("crystal code", numResults, effort, null));
        return JsonDocument.Parse(Assert.Single(handler.Requests).Body);
    }
}
