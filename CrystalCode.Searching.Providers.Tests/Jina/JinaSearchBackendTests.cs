using System.Text.Json;

namespace CrystalCode.Searching.Providers.Tests.Jina;

public sealed class JinaSearchBackendTests
{
    [Fact]
    public async Task SearchAsync_BuildsTheProviderRequest()
    {
        using var document = await TestSearch.ReadRequestAsync("jina");
        var parameters = document.RootElement.GetProperty("params");
        var arguments = parameters.GetProperty("arguments");

        Assert.Equal("tools/call", document.RootElement.GetProperty("method").GetString());
        Assert.Equal("search_web", parameters.GetProperty("name").GetString());
        Assert.Equal("crystal code", arguments.GetProperty("query").GetString());
        Assert.Equal(5, arguments.GetProperty("num").GetInt32());
    }

    [Fact]
    public async Task ClampsJinaResultCount()
    {
        using var document = await TestSearch.ReadRequestAsync("jina", numResults: 20);
        var arguments = document.RootElement
            .GetProperty("params")
            .GetProperty("arguments");

        Assert.Equal(10, arguments.GetProperty("num").GetInt32());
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
    public async Task SearchAsync_PreservesTheProviderText()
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

        var text = await TestSearch.RunAsync(handler, "jina");

        Assert.Equal(content, text);
    }
}
