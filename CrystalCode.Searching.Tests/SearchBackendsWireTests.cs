using System.Net;
using System.Text.Json;

using CrystalCode.Plugins.Search;
using CrystalCode.Searching.Http;

namespace CrystalCode.Searching.Tests;

public sealed class SearchBackendsWireTests
{
    private const string FoundBody = """{"result":{"content":[{"type":"text","text":"x"}]}}""";

    [Fact]
    public async Task ReturnsTheProviderText()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            """
            event: message
            data: {"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"hello world"}]}}
            """);

        var text = await TestSearch.RunAsync(handler);

        Assert.Equal("hello world", text);
    }

    [Fact]
    public async Task FormatsStructuredProviderText()
    {
        var content = """
            {"results":[{"url":"https://example.com","title":"Example","publish_date":null,"excerpts":["hello"]}]}
            """;
        var body = JsonSerializer.Serialize(new
        {
            result = new
            {
                content = new[] { new { type = "text", text = content } }
            }
        });
        var handler = new FakeHttpMessageHandler().Respond(body);

        var text = await TestSearch.RunAsync(handler);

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
    public async Task FallsBackToRawProviderTextWhenStructuredParsingFails()
    {
        const string content = """{"results":[}""";
        var body = JsonSerializer.Serialize(new
        {
            result = new
            {
                content = new[] { new { type = "text", text = content } }
            }
        });
        var handler = new FakeHttpMessageHandler().Respond(body);

        var text = await TestSearch.RunAsync(handler);

        Assert.Equal(content, text);
    }

    [Fact]
    public async Task PostsToTheParallelEndpointByDefault()
    {
        var handler = new FakeHttpMessageHandler().Respond(FoundBody);

        await TestSearch.RunAsync(handler);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("https://search.parallel.ai/mcp", request.Uri!.ToString());
        Assert.Contains("\"name\":\"web_search\"", request.Body, StringComparison.Ordinal);
        Assert.Contains("text/event-stream", request.Header("Accept"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddsABearerTokenForParallel()
    {
        var handler = new FakeHttpMessageHandler().Respond(FoundBody);

        await TestSearch.RunAsync(handler);

        Assert.Equal("Bearer test-key", handler.Requests[0].Header("Authorization"));
    }

    [Fact]
    public async Task AddsAnExaKeyHeaderAndUsesTheExaEndpoint()
    {
        var handler = new FakeHttpMessageHandler().Respond(FoundBody);

        await TestSearch.RunAsync(handler, "exa");

        var request = handler.Requests[0];
        Assert.Equal("https://mcp.exa.ai/mcp", request.Uri!.ToString());
        Assert.Equal("test-key", request.Header("x-api-key"));
        Assert.Contains("web_search_exa", request.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task ReportsAnHttpStatusFailure(HttpStatusCode status, bool canFallBack)
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => TestResponses.Status(status));

        var exception = await Assert.ThrowsAsync<PluginSearchException>(
            () => TestSearch.RunAsync(handler));

        Assert.Equal($"Parallel search failed with HTTP status {(int)status}.", exception.Message);
        Assert.Equal(canFallBack, exception.CanFallBack);
    }

    [Fact]
    public async Task ReportsANetworkFailure()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => throw new HttpRequestException("boom"));

        var exception = await Assert.ThrowsAsync<PluginSearchException>(
            () => TestSearch.RunAsync(handler));

        Assert.Equal("Network request failed or timed out.", exception.Message);
        Assert.True(exception.CanFallBack);
    }

    [Fact]
    public async Task CapsTheResponseSize()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            new string('a', SearchHttp.MaximumResponseBytes + 1));

        var exception = await Assert.ThrowsAsync<PluginSearchException>(
            () => TestSearch.RunAsync(handler));

        Assert.Contains("Response too large", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReturnsEmptyTextForAnEmptyMcpResult()
    {
        var handler = new FakeHttpMessageHandler().Respond("""{"result":{"content":[]}}""");

        var text = await TestSearch.RunAsync(handler);

        Assert.Empty(text);
    }

    [Fact]
    public async Task PostsToTavilyWithABearerToken()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            """{"results":[{"title":"Example","url":"https://example.com","content":"hello"}]}""");

        var text = await TestSearch.RunAsync(
            handler, "tavily", new PluginSearchRequest("crystal", 5, "deep", null));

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
    public async Task ReportsInvalidJsonFromARestProvider()
    {
        var handler = new FakeHttpMessageHandler().Respond("not json");

        var exception = await Assert.ThrowsAsync<PluginSearchException>(
            () => TestSearch.RunAsync(handler, "tavily"));

        Assert.Equal("The search provider returned an invalid JSON response.", exception.Message);
    }

    [Fact]
    public async Task PostsToBochaWithABearerToken()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            """
            {"code":200,"data":{"webPages":{"value":[
              {"name":"Example","url":"https://example.com","summary":"hello","siteName":"Example"}
            ]}}}
            """);

        var text = await TestSearch.RunAsync(handler, "bocha");

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.bocha.cn/v1/web-search", request.Uri!.ToString());
        Assert.Equal("Bearer test-key", request.Header("Authorization"));
        Assert.Contains("\"count\":8", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"summary\":true", request.Body, StringComparison.Ordinal);
        Assert.Equal(
            TestText.NormalizeLineEndings("""
            Title: Example
            URL: https://example.com
            Published: N/A
            Site: Example
            Highlights:
            hello
            """),
            text);
    }

    [Fact]
    public async Task PostsToPerplexityWithABearerToken()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            """{"results":[{"title":"Example","url":"https://example.com","snippet":"hello"}],"id":"x"}""");

        var text = await TestSearch.RunAsync(
            handler, "perplexity", new PluginSearchRequest("crystal", 8, "fast", null));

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
    public async Task PostsToJinaWithABearerToken()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            """
            {"result":{"content":[{"type":"text","text":"title: Example\nurl: https://example.com"}]}}
            """);

        var text = await TestSearch.RunAsync(handler, "jina");

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://mcp.jina.ai/v1", request.Uri!.ToString());
        Assert.Equal("application/json, text/event-stream", request.Header("Accept"));
        Assert.Equal("Bearer test-key", request.Header("Authorization"));
        Assert.Contains("\"name\":\"search_web\"", request.Body, StringComparison.Ordinal);
        Assert.Equal("title: Example\nurl: https://example.com", text);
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

    [Theory]
    [InlineData("exa")]
    [InlineData("jina")]
    public async Task LeavesNonParallelMcpTextUnchanged(string provider)
    {
        const string content = """
            {"results":[{"url":"https://example.com","publish_date":"2026-10-10","excerpts":["hello"]}]}
            """;
        var body = JsonSerializer.Serialize(new
        {
            result = new
            {
                content = new[] { new { type = "text", text = content } }
            }
        });
        var handler = new FakeHttpMessageHandler().Respond(body);

        var text = await TestSearch.RunAsync(handler, provider);

        Assert.Equal(content, text);
    }
}
