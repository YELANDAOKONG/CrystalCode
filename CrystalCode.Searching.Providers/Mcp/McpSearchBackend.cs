using System.Text.Json.Nodes;

using CrystalCode.Searching;
using CrystalCode.Searching.Providers.Http;

namespace CrystalCode.Searching.Providers.Mcp;

/// <summary>Shares the MCP tool-call envelope and result decoding between search providers.</summary>
internal abstract class McpSearchBackend(SearchHttp http) : SearchBackend(http)
{
    protected abstract string ToolName { get; }
    protected sealed override string Accept => "application/json, text/event-stream";

    protected sealed override JsonObject BuildBody(SearchRequest request) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = 1,
        ["method"] = "tools/call",
        ["params"] = new JsonObject
        {
            ["name"] = ToolName,
            ["arguments"] = BuildArguments(request)
        }
    };

    protected sealed override string ReadResponse(string body) =>
        FormatText(McpSearchResponse.Read(body));

    protected abstract JsonObject BuildArguments(SearchRequest request);

    protected virtual string FormatText(string text) => text;
}
