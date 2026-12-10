using System.Reflection;

using CrystalCode.Searching;
using CrystalCode.Searching.Interfaces;

namespace CrystalCode.Searching.Providers.Tests;

public sealed class SearchProvidersTests
{
    [Fact]
    public void Assemblies_AdaptersDependOnlyOnTheNeutralCrystalContract()
    {
        var contract = typeof(IWebSearchBackend).Assembly;
        var adapters = typeof(SearchProviders).Assembly;

        Assert.Equal("CrystalCode.Searching", contract.GetName().Name);
        Assert.Equal("CrystalCode.Searching.Providers", adapters.GetName().Name);
        Assert.DoesNotContain(contract.GetReferencedAssemblies(), IsCrystalAssembly);
        Assert.Equal(
            contract.GetName().Name,
            Assert.Single(adapters.GetReferencedAssemblies(), IsCrystalAssembly).Name);
    }

    [Theory]
    [InlineData("parallel", "PARALLEL_API_KEY", "https://search.parallel.ai/mcp", false)]
    [InlineData("exa", "EXA_API_KEY", "https://mcp.exa.ai/mcp", false)]
    [InlineData("tavily", "TAVILY_API_KEY", "https://api.tavily.com/search", true)]
    [InlineData("bocha", "BOCHA_API_KEY", "https://api.bocha.cn/v1/web-search", true)]
    [InlineData("perplexity", "PERPLEXITY_API_KEY", "https://api.perplexity.ai/search", true)]
    [InlineData("jina", "JINA_API_KEY", "https://mcp.jina.ai/v1", true)]
    [InlineData("firecrawl", "FIRECRAWL_API_KEY", "https://api.firecrawl.dev/v2/search", true)]
    public async Task SearchAsync_UsesTheBackendDefaults(
        string name, string keyVariable, string endpoint, bool requiresKey)
    {
        using var handler = new FakeHttpMessageHandler().Respond(TestSearch.EmptyResponse(name));
        using var http = new HttpClient(handler);
        var backend = TestSearch.CreateBackend(new SearchProviders(http, TestEnvironment.Empty), name);

        await backend.SearchAsync(new SearchRequest("crystal", 8, "auto", null),
            requiresKey ? "test-key" : null, CancellationToken.None);

        Assert.Equal(keyVariable, backend.KeyVariable);
        Assert.Equal(name, backend.Name);
        Assert.Equal(requiresKey, backend.RequiresKey);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(endpoint, request.Uri!.ToString());
        Assert.Equal(requiresKey ? "Bearer test-key" : null, request.Header("Authorization"));
    }

    [Theory]
    [InlineData("CRYSTAL_EXA_MCP_URL", "exa", "  http://localhost:1234/mcp  ", "http://localhost:1234/mcp")]
    [InlineData("CRYSTAL_PARALLEL_MCP_URL", "parallel", "   ", "https://search.parallel.ai/mcp")]
    [InlineData("CRYSTAL_TAVILY_SEARCH_URL", "tavily", "http://localhost:1234/search", "http://localhost:1234/search")]
    public async Task SearchAsync_ResolvesOnlyTheEndpointFromTheEnvironment(
        string variable, string name, string value, string expectedEndpoint)
    {
        using var handler = new FakeHttpMessageHandler().Respond(TestSearch.EmptyResponse(name));
        var environment = TestEnvironment.From((variable, value), ("EXA_API_KEY", "ignored-key"));

        await TestSearch.RunAsync(handler, name, apiKey: "supplied-key", environment: environment);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(expectedEndpoint, request.Uri!.ToString());
        Assert.Equal(name == "exa" ? "supplied-key" : "Bearer supplied-key",
            request.Header(name == "exa" ? "x-api-key" : "Authorization"));
    }

    [Fact]
    public async Task SearchAsync_RejectsAnInvalidEndpointBeforeSending()
    {
        var handler = new FakeHttpMessageHandler();
        var environment = TestEnvironment.From(("CRYSTAL_EXA_MCP_URL", "not a url"));

        var error = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler, "exa", environment: environment));

        Assert.Equal(
            "Environment variable CRYSTAL_EXA_MCP_URL must be an absolute http or https URL.", error.Message);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("tavily")]
    [InlineData("bocha")]
    [InlineData("perplexity")]
    [InlineData("jina")]
    [InlineData("firecrawl")]
    public async Task SearchAsync_RequiresTheSuppliedKeyBeforeSending(string name)
    {
        var handler = new FakeHttpMessageHandler();

        var error = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler, name, apiKey: null));

        Assert.StartsWith("An API key is required", error.Message, StringComparison.Ordinal);
        Assert.False(error.CanFallBack);
        Assert.Empty(handler.Requests);
    }

    private static bool IsCrystalAssembly(AssemblyName assembly) =>
        assembly.Name?.StartsWith("Crystal", StringComparison.Ordinal) is true;
}
