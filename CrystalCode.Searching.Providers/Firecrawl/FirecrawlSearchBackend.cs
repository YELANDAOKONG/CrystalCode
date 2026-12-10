using System.Text.Json;
using System.Text.Json.Nodes;

using CrystalCode.Searching;
using CrystalCode.Searching.Providers.Http;
using CrystalCode.Searching.Providers.Responses;
using CrystalCode.Searching.Providers.Rest;

namespace CrystalCode.Searching.Providers.Firecrawl;

internal sealed class FirecrawlSearchBackend(SearchHttp http) : RestSearchBackend(http)
{
    private const int MaximumResults = 100;

    public override string Name => "firecrawl";
    public override string Title => "Firecrawl";
    public override string KeyVariable => "FIRECRAWL_API_KEY";

    protected override string DefaultEndpoint => "https://api.firecrawl.dev/v2/search";
    protected override string EndpointVariable => "CRYSTAL_FIRECRAWL_SEARCH_URL";

    protected override JsonObject BuildBody(SearchRequest request) => new()
    {
        ["query"] = request.Query,
        ["limit"] = Math.Clamp(request.NumResults, 1, MaximumResults),
        ["sources"] = new JsonArray { "web" },
        ["highlights"] = true
    };

    protected override bool HasError(JsonElement root) =>
        base.HasError(root) || SearchJson.Property(root, "success").ValueKind == JsonValueKind.False;

    protected override IEnumerable<SearchResultItem> ReadResults(JsonElement root)
    {
        var data = SearchJson.Property(root, "data");
        foreach (var result in SearchJson.Array(data, "web"))
        {
            if (SearchJson.String(result, "url") is { } url)
            {
                yield return new SearchResultItem(
                    SearchJson.String(result, "title"),
                    url,
                    Published: null,
                    Site: null,
                    Updated: null,
                    SearchJson.Highlights(result, "description"));
            }
        }
    }
}
