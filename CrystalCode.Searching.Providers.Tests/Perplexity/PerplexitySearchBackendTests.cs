using CrystalCode.Searching;

namespace CrystalCode.Searching.Providers.Tests.Perplexity;

public sealed class PerplexitySearchBackendTests
{
    [Fact]
    public async Task SearchAsync_BuildsTheProviderRequest()
    {
        using var document = await TestSearch.ReadRequestAsync("perplexity", effort: "fast");
        var root = document.RootElement;

        Assert.False(root.TryGetProperty("jsonrpc", out _));
        Assert.Equal("crystal code", root.GetProperty("query").GetString());
        Assert.Equal(5, root.GetProperty("max_results").GetInt32());
        Assert.Equal("fast", root.GetProperty("search_type").GetString());
    }

    [Fact]
    public async Task PostsToPerplexityWithABearerToken()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            """{"results":[{"title":"Example","url":"https://example.com","snippet":"hello"}],"id":"x"}""");

        var text = await TestSearch.RunAsync(
            handler, "perplexity", new SearchRequest("crystal", 8, "fast", null));

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.perplexity.ai/search", request.Uri!.ToString());
        Assert.Equal("Bearer test-key", request.Header("Authorization"));
        Assert.Contains("\"search_type\":\"fast\"", request.Body, StringComparison.Ordinal);
        Assert.Equal(
            TestText.NormalizeLineEndings("""
            Title: Example
            URL: https://example.com
            Published: N/A
            Highlights:
            hello
            """),
            text);
    }

    [Fact]
    public async Task ReadsPerplexityResults()
    {
        var body = """
            {
              "results": [
                {
                  "title": "Example",
                  "url": "https://example.com",
                  "snippet": "a useful excerpt",
                  "date": "2026-10-13",
                  "last_updated": "2026-10-14"
                }
              ],
              "id": "search-1"
            }
            """;

        var text = await TestSearch.RunAsync(new FakeHttpMessageHandler().Respond(body), "perplexity");
        Assert.Equal(
            TestText.NormalizeLineEndings("""
            Title: Example
            URL: https://example.com
            Published: 2026-10-13
            Updated: 2026-10-14
            Highlights:
            a useful excerpt
            """),
            text);
    }
}
