using CrystalCode.Searching;

namespace CrystalCode.Searching.Providers.Tests.Tavily;

public sealed class TavilySearchBackendTests
{
    [Fact]
    public async Task SearchAsync_BuildsTheProviderRequest()
    {
        using var document = await TestSearch.ReadRequestAsync("tavily", effort: "deep");
        var root = document.RootElement;

        Assert.False(root.TryGetProperty("jsonrpc", out _));
        Assert.Equal("crystal code", root.GetProperty("query").GetString());
        Assert.Equal(5, root.GetProperty("max_results").GetInt32());
        Assert.Equal("advanced", root.GetProperty("search_depth").GetString());
        Assert.False(root.GetProperty("include_answer").GetBoolean());
        Assert.True(root.GetProperty("include_published_date").GetBoolean());
    }

    [Fact]
    public async Task PostsToTavilyWithABearerToken()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            """{"results":[{"title":"Example","url":"https://example.com","content":"hello"}]}""");

        var text = await TestSearch.RunAsync(
            handler, "tavily", new SearchRequest("crystal", 5, "deep", null));

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.tavily.com/search", request.Uri!.ToString());
        Assert.Equal("application/json", request.Header("Accept"));
        Assert.Equal("Bearer test-key", request.Header("Authorization"));
        Assert.Contains("\"search_depth\":\"advanced\"", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"max_results\":5", request.Body, StringComparison.Ordinal);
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
    public async Task ReadsTavilyResults()
    {
        var body = """
            {
              "results": [
                {
                  "title": "Example",
                  "url": "https://example.com",
                  "content": "a useful excerpt",
                  "published_date": "2026-10-13"
                }
              ]
            }
            """;

        var text = await TestSearch.RunAsync(new FakeHttpMessageHandler().Respond(body), "tavily");
        Assert.Equal(
            TestText.NormalizeLineEndings("""
            Title: Example
            URL: https://example.com
            Published: 2026-10-13
            Highlights:
            a useful excerpt
            """),
            text);
    }

    [Fact]
    public async Task ReadsATavilyErrorDetail()
    {
        var body = """{"detail":{"error":"invalid api key"}}""";

        var handler = new FakeHttpMessageHandler().Respond(body);
        var failure = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler, "tavily"));

        Assert.Equal("The search provider returned an error.", failure.Message);
        Assert.False(failure.CanFallBack);
    }
}
