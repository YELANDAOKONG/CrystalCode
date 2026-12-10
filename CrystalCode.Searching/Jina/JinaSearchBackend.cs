using System.Text.Json.Nodes;

using CrystalCode.Plugins.Search;
using CrystalCode.Searching.Http;
using CrystalCode.Searching.Mcp;

namespace CrystalCode.Searching.Jina;

internal sealed class JinaSearchBackend(SearchHttp http) : McpSearchBackend(http)
{
    private const int MaximumResults = 10;

    public override string Name => "jina";
    public override string Title => "Jina";
    public override string KeyVariable => "JINA_API_KEY";

    protected override string DefaultEndpoint => "https://mcp.jina.ai/v1";
    protected override string EndpointVariable => "CRYSTAL_JINA_MCP_URL";
    protected override string ToolName => "search_web";

    protected override JsonObject BuildArguments(PluginSearchRequest request) => new()
    {
        ["query"] = request.Query,
        ["num"] = Math.Clamp(request.NumResults, 1, MaximumResults)
    };
}
