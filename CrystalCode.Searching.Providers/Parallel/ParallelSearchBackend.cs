using System.Text.Json.Nodes;

using CrystalCode.Searching;
using CrystalCode.Searching.Providers.Http;
using CrystalCode.Searching.Providers.Mcp;

namespace CrystalCode.Searching.Providers.Parallel;

internal sealed class ParallelSearchBackend(SearchHttp http) : McpSearchBackend(http)
{
    public override string Name => "parallel";
    public override string Title => "Parallel";
    public override string KeyVariable => "PARALLEL_API_KEY";
    public override bool RequiresKey => false;

    protected override string DefaultEndpoint => "https://search.parallel.ai/mcp";
    protected override string EndpointVariable => "CRYSTAL_PARALLEL_MCP_URL";
    protected override string ToolName => "web_search";

    protected override JsonObject BuildArguments(SearchRequest request) => new()
    {
        ["objective"] = request.Query,
        ["search_queries"] = new JsonArray { request.Query }
    };

    protected override string FormatText(string text) => ParallelSearchResponse.Format(text);
}
