using System.Text.Json;

namespace CrystalCode.Searching.Providers.Tests.Exa;

public sealed class ExaSearchBackendTests
{
    private const string FoundBody = """{"result":{"content":[{"type":"text","text":"x"}]}}""";

    [Fact]
    public async Task SearchAsync_BuildsTheProviderRequest()
    {
        using var document = await TestSearch.ReadRequestAsync("exa", effort: "deep");
        var root = document.RootElement;
        var parameters = root.GetProperty("params");
        var arguments = parameters.GetProperty("arguments");

        Assert.Equal("2.0", root.GetProperty("jsonrpc").GetString());
        Assert.Equal(1, root.GetProperty("id").GetInt32());
        Assert.Equal("tools/call", root.GetProperty("method").GetString());
        Assert.Equal("web_search_exa", parameters.GetProperty("name").GetString());
        Assert.Equal("crystal code", arguments.GetProperty("query").GetString());
        Assert.Equal("crystal code", arguments.GetProperty("objective").GetString());
        Assert.Equal(5, arguments.GetProperty("numResults").GetInt32());
        Assert.Equal(10_000, arguments.GetProperty("contextMaxCharacters").GetInt32());
        Assert.Equal("deep", arguments.GetProperty("type").GetString());
        Assert.Equal("fallback", arguments.GetProperty("livecrawl").GetString());
        Assert.False(arguments.TryGetProperty("session_id", out _));
        Assert.False(arguments.TryGetProperty("model_name", out _));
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

        var text = await TestSearch.RunAsync(handler, "exa");

        Assert.Equal(content, text);
    }
}
