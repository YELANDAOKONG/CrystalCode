using CrystalCode.Searching;

namespace CrystalCode.Searching.Providers.Tests.Firecrawl;

public sealed class FirecrawlSearchBackendTests
{
    [Fact]
    public async Task SearchAsync_BuildsTheProviderRequest()
    {
        using var document = await TestSearch.ReadRequestAsync("firecrawl");
        var root = document.RootElement;

        Assert.False(root.TryGetProperty("jsonrpc", out _));
        Assert.Equal("crystal code", root.GetProperty("query").GetString());
        Assert.Equal(5, root.GetProperty("limit").GetInt32());
        Assert.Equal(
            ["web"],
            root.GetProperty("sources").EnumerateArray().Select(item => item.GetString()));
        Assert.True(root.GetProperty("highlights").GetBoolean());
    }

    [Fact]
    public async Task PostsToFirecrawlWithABearerToken()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            """{"success":true,"data":{"web":[{"title":"Example","url":"https://example.com","description":"hello"}]}}""");

        var text = await TestSearch.RunAsync(handler, "firecrawl");

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.firecrawl.dev/v2/search", request.Uri!.ToString());
        Assert.Equal("Bearer test-key", request.Header("Authorization"));
        Assert.Contains("\"sources\":[\"web\"]", request.Body, StringComparison.Ordinal);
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
    public async Task ReadsFirecrawlResults()
    {
        var body = """
            {
              "success": true,
              "data": {
                "web": [
                  {
                    "title": "Example",
                    "url": "https://example.com",
                    "description": "a useful excerpt"
                  }
                ]
              }
            }
            """;

        var text = await TestSearch.RunAsync(new FakeHttpMessageHandler().Respond(body), "firecrawl");
        Assert.Equal(
            TestText.NormalizeLineEndings("""
            Title: Example
            URL: https://example.com
            Published: N/A
            Highlights:
            a useful excerpt
            """),
            text);
    }

    [Fact]
    public async Task ReadsAFirecrawlError()
    {
        var body = """{"success":false,"error":"rate limited"}""";

        var handler = new FakeHttpMessageHandler().Respond(body);
        var failure = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler, "firecrawl"));

        Assert.Equal("The search provider returned an error.", failure.Message);
        Assert.False(failure.CanFallBack);
    }
}
