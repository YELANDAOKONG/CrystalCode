using System.Text.Json;

namespace CrystalCode.Searching.Providers.Tests.Parallel;

public sealed class ParallelSearchBackendTests
{
    private const string FoundBody = """{"result":{"content":[{"type":"text","text":"x"}]}}""";

    [Fact]
    public async Task SearchAsync_BuildsTheProviderRequest()
    {
        using var document = await TestSearch.ReadRequestAsync("parallel", effort: "deep");
        var parameters = document.RootElement.GetProperty("params");
        var arguments = parameters.GetProperty("arguments");

        Assert.Equal("web_search", parameters.GetProperty("name").GetString());
        Assert.Equal("crystal code", arguments.GetProperty("objective").GetString());
        Assert.Equal(
            ["crystal code"],
            arguments.GetProperty("search_queries").EnumerateArray().Select(item => item.GetString()));
        Assert.False(arguments.TryGetProperty("session_id", out _));
        Assert.False(arguments.TryGetProperty("model_name", out _));
        Assert.False(arguments.TryGetProperty("numResults", out _));
        Assert.False(arguments.TryGetProperty("contextMaxCharacters", out _));
    }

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
    public async Task ReturnsEmptyTextForAnEmptyMcpResult()
    {
        var handler = new FakeHttpMessageHandler().Respond("""{"result":{"content":[]}}""");

        var text = await TestSearch.RunAsync(handler);

        Assert.Empty(text);
    }
}
