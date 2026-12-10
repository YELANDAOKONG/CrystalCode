using CrystalCode.Searching;

namespace CrystalCode.Searching.Providers.Tests.Bocha;

public sealed class BochaSearchBackendTests
{
    [Fact]
    public async Task SearchAsync_BuildsTheProviderRequest()
    {
        using var document = await TestSearch.ReadRequestAsync("bocha");
        var root = document.RootElement;

        Assert.False(root.TryGetProperty("jsonrpc", out _));
        Assert.Equal("crystal code", root.GetProperty("query").GetString());
        Assert.Equal(5, root.GetProperty("count").GetInt32());
        Assert.True(root.GetProperty("summary").GetBoolean());
        Assert.Equal("noLimit", root.GetProperty("freshness").GetString());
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

    [Theory]
    [InlineData("""{"code":403,"msg":"insufficient balance"}""")]
    [InlineData("""{"code":"403","message":"insufficient balance"}""")]
    public async Task ReadsABochaError(string body)
    {
        var handler = new FakeHttpMessageHandler().Respond(body);
        var failure = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler, "bocha"));

        Assert.Equal("The search provider returned an error.", failure.Message);
        Assert.False(failure.CanFallBack);
    }
}
