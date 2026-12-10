using System.Text.Json.Nodes;

using CrystalCode.Plugins.Search;
using CrystalCode.Searching.Http;
using CrystalCode.Searching.Mcp;

namespace CrystalCode.Searching.Exa;

internal sealed class ExaSearchBackend(SearchHttp http) : McpSearchBackend(http)
{
    private const int ContextCharacters = 10_000;

    public override string Name => "exa";
    public override string Title => "Exa";
    public override string KeyVariable => "EXA_API_KEY";
    public override bool RequiresKey => false;

    protected override string DefaultEndpoint => "https://mcp.exa.ai/mcp";
    protected override string EndpointVariable => "CRYSTAL_EXA_MCP_URL";
    protected override string ToolName => "web_search_exa";

    protected override JsonObject BuildArguments(PluginSearchRequest request) => new()
    {
        ["query"] = request.Query,
        ["objective"] = request.Query,
        ["type"] = request.Effort,
        ["numResults"] = request.NumResults,
        ["livecrawl"] = "fallback",
        ["contextMaxCharacters"] = ContextCharacters
    };

    protected override void ApplyCredential(HttpRequestMessage message, string apiKey) =>
        message.Headers.Add("x-api-key", apiKey);
}
