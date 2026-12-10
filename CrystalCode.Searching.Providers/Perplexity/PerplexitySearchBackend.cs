using System.Text.Json;
using System.Text.Json.Nodes;

using CrystalCode.Searching;
using CrystalCode.Searching.Providers.Http;
using CrystalCode.Searching.Providers.Responses;
using CrystalCode.Searching.Providers.Rest;

namespace CrystalCode.Searching.Providers.Perplexity;

internal sealed class PerplexitySearchBackend(SearchHttp http) : RestSearchBackend(http)
{
    private const int MaximumResults = 20;

    public override string Name => "perplexity";
    public override string Title => "Perplexity";
    public override string KeyVariable => "PERPLEXITY_API_KEY";

    protected override string DefaultEndpoint => "https://api.perplexity.ai/search";
    protected override string EndpointVariable => "CRYSTAL_PERPLEXITY_SEARCH_URL";

    protected override JsonObject BuildBody(SearchRequest request) => new()
    {
        ["query"] = request.Query,
        ["max_results"] = Math.Clamp(request.NumResults, 1, MaximumResults),
        ["search_type"] = request.Effort == "fast" ? "fast" : "web"
    };

    protected override IEnumerable<SearchResultItem> ReadResults(JsonElement root)
    {
        foreach (var result in SearchJson.Array(root, "results"))
        {
            if (SearchJson.String(result, "url") is { } url)
            {
                yield return new SearchResultItem(
                    SearchJson.String(result, "title"),
                    url,
                    SearchJson.String(result, "date"),
                    Site: null,
                    SearchJson.String(result, "last_updated"),
                    SearchJson.Highlights(result, "snippet"));
            }
        }
    }
}
