using System.Text.Json;
using System.Text.Json.Nodes;

using CrystalCode.Searching;
using CrystalCode.Searching.Providers.Http;
using CrystalCode.Searching.Providers.Responses;
using CrystalCode.Searching.Providers.Rest;

namespace CrystalCode.Searching.Providers.Bocha;

internal sealed class BochaSearchBackend(SearchHttp http) : RestSearchBackend(http)
{
    private const int MaximumResults = 50;
    private const int SuccessCode = 200;

    public override string Name => "bocha";
    public override string Title => "Bocha";
    public override string KeyVariable => "BOCHA_API_KEY";

    protected override string DefaultEndpoint => "https://api.bocha.cn/v1/web-search";
    protected override string EndpointVariable => "CRYSTAL_BOCHA_SEARCH_URL";

    protected override JsonObject BuildBody(SearchRequest request) => new()
    {
        ["query"] = request.Query,
        ["count"] = Math.Clamp(request.NumResults, 1, MaximumResults),
        ["summary"] = true,
        ["freshness"] = "noLimit"
    };

    protected override bool HasError(JsonElement root) =>
        base.HasError(root) || IsFailureCode(SearchJson.Property(root, "code"));

    protected override IEnumerable<SearchResultItem> ReadResults(JsonElement root)
    {
        var data = SearchJson.Property(root, "data");
        var webPages = SearchJson.Property(data, "webPages");
        foreach (var result in SearchJson.Array(webPages, "value"))
        {
            if (SearchJson.String(result, "url") is { } url)
            {
                var highlight = SearchJson.String(result, "summary") ?? SearchJson.String(result, "snippet");
                yield return new SearchResultItem(
                    SearchJson.String(result, "name"),
                    url,
                    SearchJson.String(result, "datePublished"),
                    SearchJson.String(result, "siteName"),
                    Updated: null,
                    highlight is null ? [] : [highlight]);
            }
        }
    }

    private static bool IsFailureCode(JsonElement code) => code.ValueKind switch
    {
        JsonValueKind.Number => !code.TryGetInt32(out var value) || value != SuccessCode,
        JsonValueKind.String => !string.Equals(code.GetString(), "200", StringComparison.Ordinal),
        _ => false
    };
}
