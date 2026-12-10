using System.Text.Json;
using System.Text.Json.Nodes;

using CrystalCode.Searching;
using CrystalCode.Searching.Providers.Http;
using CrystalCode.Searching.Providers.Responses;
using CrystalCode.Searching.Providers.Rest;

namespace CrystalCode.Searching.Providers.Tavily;

internal sealed class TavilySearchBackend(SearchHttp http) : RestSearchBackend(http)
{
    private const int MaximumResults = 20;

    public override string Name => "tavily";
    public override string Title => "Tavily";
    public override string KeyVariable => "TAVILY_API_KEY";

    protected override string DefaultEndpoint => "https://api.tavily.com/search";
    protected override string EndpointVariable => "CRYSTAL_TAVILY_SEARCH_URL";

    protected override JsonObject BuildBody(SearchRequest request) => new()
    {
        ["query"] = request.Query,
        ["max_results"] = Math.Clamp(request.NumResults, 1, MaximumResults),
        ["search_depth"] = request.Effort switch
        {
            "fast" => "fast",
            "deep" => "advanced",
            _ => "basic"
        },
        ["include_answer"] = false,
        ["include_published_date"] = true
    };

    protected override bool HasError(JsonElement root) =>
        base.HasError(root) || HasErrorValue(SearchJson.Property(root, "detail"));

    protected override IEnumerable<SearchResultItem> ReadResults(JsonElement root)
    {
        foreach (var result in SearchJson.Array(root, "results"))
        {
            if (SearchJson.String(result, "url") is { } url)
            {
                yield return new SearchResultItem(
                    SearchJson.String(result, "title"),
                    url,
                    SearchJson.String(result, "published_date"),
                    Site: null,
                    Updated: null,
                    SearchJson.Highlights(result, "content"));
            }
        }
    }
}
