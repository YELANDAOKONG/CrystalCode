using CrystalCode.Plugins.Search;

namespace CrystalCode.Searching.Tests.Rest;

public sealed class RestSearchBackendTests
{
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
    public async Task ReadsBochaResults()
    {
        var body = """
            {
              "code": 200,
              "data": {
                "webPages": {
                  "value": [
                    {
                      "name": "Example",
                      "url": "https://example.com",
                      "summary": "a detailed summary",
                      "snippet": "a short snippet",
                      "siteName": "Example Site",
                      "datePublished": "2026-10-13T00:00:00+08:00"
                    }
                  ]
                }
              }
            }
            """;

        var text = await TestSearch.RunAsync(new FakeHttpMessageHandler().Respond(body), "bocha");
        Assert.Equal(
            TestText.NormalizeLineEndings("""
            Title: Example
            URL: https://example.com
            Published: 2026-10-13T00:00:00+08:00
            Site: Example Site
            Highlights:
            a detailed summary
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

    [Theory]
    [InlineData("tavily", """{"results":[]}""")]
    [InlineData("bocha", """{"code":200,"data":{"webPages":{"value":[]}}}""")]
    [InlineData("perplexity", """{"results":[]}""")]
    [InlineData("firecrawl", """{"success":true,"data":{"web":[]}}""")]
    public async Task ReturnsEmptyTextForNoResults(string providerName, string body)
    {
        var text = await TestSearch.RunAsync(new FakeHttpMessageHandler().Respond(body), providerName);
        Assert.Equal(string.Empty, text);
    }

    [Theory]
    [InlineData("""{"code":403,"msg":"insufficient balance"}""")]
    [InlineData("""{"code":"403","message":"insufficient balance"}""")]
    public async Task ReadsABochaError(string body)
    {
        var handler = new FakeHttpMessageHandler().Respond(body);
        var failure = await Assert.ThrowsAsync<PluginSearchException>(
            () => TestSearch.RunAsync(handler, "bocha"));

        Assert.Equal("The search provider returned an error.", failure.Message);
        Assert.False(failure.CanFallBack);
    }

    [Fact]
    public async Task ReadsAFirecrawlError()
    {
        var body = """{"success":false,"error":"rate limited"}""";

        var handler = new FakeHttpMessageHandler().Respond(body);
        var failure = await Assert.ThrowsAsync<PluginSearchException>(
            () => TestSearch.RunAsync(handler, "firecrawl"));

        Assert.Equal("The search provider returned an error.", failure.Message);
        Assert.False(failure.CanFallBack);
    }

    [Fact]
    public async Task ReadsATavilyErrorDetail()
    {
        var body = """{"detail":{"error":"invalid api key"}}""";

        var handler = new FakeHttpMessageHandler().Respond(body);
        var failure = await Assert.ThrowsAsync<PluginSearchException>(
            () => TestSearch.RunAsync(handler, "tavily"));

        Assert.Equal("The search provider returned an error.", failure.Message);
        Assert.False(failure.CanFallBack);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    public async Task RejectsBodiesThatAreNotJsonObjects(string body)
    {
        var handler = new FakeHttpMessageHandler().Respond(body);
        var failure = await Assert.ThrowsAsync<PluginSearchException>(
            () => TestSearch.RunAsync(handler, "tavily"));

        Assert.Equal("The search provider returned an invalid JSON response.", failure.Message);
    }

    [Theory]
    [InlineData("tavily", """{"results":[null,42,"text",{}]}""")]
    [InlineData("bocha", """{"data":{"webPages":{"value":[null]}}}""")]
    [InlineData("perplexity", """{"results":[null]}""")]
    [InlineData("firecrawl", """{"data":{"web":[null]}}""")]
    public async Task SkipsInvalidItems(string provider, string body)
    {
        var text = await TestSearch.RunAsync(new FakeHttpMessageHandler().Respond(body), provider);

        Assert.Empty(text);
    }
}
