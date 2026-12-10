using System.Text.Json;

using CrystalCode.Plugins.Search;

namespace CrystalCode.Searching.Tests;

public sealed class SearchRequestTests
{
    [Fact]
    public async Task BuildsAnExaRequest()
    {
        using var document = await ReadRequestAsync("exa", effort: "deep");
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
    public async Task BuildsAParallelRequest()
    {
        using var document = await ReadRequestAsync("parallel", effort: "deep");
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
    public async Task BuildsAJinaRequest()
    {
        using var document = await ReadRequestAsync("jina");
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
        using var document = await ReadRequestAsync("jina", numResults: 20);
        var arguments = document.RootElement
            .GetProperty("params")
            .GetProperty("arguments");

        Assert.Equal(10, arguments.GetProperty("num").GetInt32());
    }

    [Fact]
    public async Task BuildsATavilyRequest()
    {
        using var document = await ReadRequestAsync("tavily", effort: "deep");
        var root = document.RootElement;

        Assert.False(root.TryGetProperty("jsonrpc", out _));
        Assert.Equal("crystal code", root.GetProperty("query").GetString());
        Assert.Equal(5, root.GetProperty("max_results").GetInt32());
        Assert.Equal("advanced", root.GetProperty("search_depth").GetString());
        Assert.False(root.GetProperty("include_answer").GetBoolean());
        Assert.True(root.GetProperty("include_published_date").GetBoolean());
    }

    [Fact]
    public async Task BuildsABochaRequest()
    {
        using var document = await ReadRequestAsync("bocha");
        var root = document.RootElement;

        Assert.False(root.TryGetProperty("jsonrpc", out _));
        Assert.Equal("crystal code", root.GetProperty("query").GetString());
        Assert.Equal(5, root.GetProperty("count").GetInt32());
        Assert.True(root.GetProperty("summary").GetBoolean());
        Assert.Equal("noLimit", root.GetProperty("freshness").GetString());
    }

    [Fact]
    public async Task BuildsAPerplexityRequest()
    {
        using var document = await ReadRequestAsync("perplexity", effort: "fast");
        var root = document.RootElement;

        Assert.False(root.TryGetProperty("jsonrpc", out _));
        Assert.Equal("crystal code", root.GetProperty("query").GetString());
        Assert.Equal(5, root.GetProperty("max_results").GetInt32());
        Assert.Equal("fast", root.GetProperty("search_type").GetString());
    }

    [Fact]
    public async Task BuildsAFirecrawlRequest()
    {
        using var document = await ReadRequestAsync("firecrawl");
        var root = document.RootElement;

        Assert.False(root.TryGetProperty("jsonrpc", out _));
        Assert.Equal("crystal code", root.GetProperty("query").GetString());
        Assert.Equal(5, root.GetProperty("limit").GetInt32());
        Assert.Equal(
            ["web"],
            root.GetProperty("sources").EnumerateArray().Select(item => item.GetString()));
        Assert.True(root.GetProperty("highlights").GetBoolean());
    }

    private static async Task<JsonDocument> ReadRequestAsync(
        string provider,
        int numResults = 5,
        string effort = "auto")
    {
        var handler = new FakeHttpMessageHandler().Respond("""{"result":{"content":[]}}""");
        await TestSearch.RunAsync(handler, provider, new PluginSearchRequest("crystal code", numResults, effort, null));
        return JsonDocument.Parse(Assert.Single(handler.Requests).Body);
    }
}
