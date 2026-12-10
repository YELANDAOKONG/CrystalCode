using System.Text.Json;

using CrystalCode.Searching;
using CrystalCode.Searching.Providers.Http;
using CrystalCode.Searching.Providers.Responses;

namespace CrystalCode.Searching.Providers.Rest;

/// <summary>Decodes the JSON response and renders the results mapped by a REST provider.</summary>
internal abstract class RestSearchBackend(SearchHttp http) : SearchBackend(http)
{
    protected sealed override string ReadResponse(string body)
    {
        using var document = ParseObject(body);
        var root = document.RootElement;
        if (HasError(root))
        {
            throw new SearchException("The search provider returned an error.");
        }

        return SearchResultRenderer.Render(ReadResults(root));
    }

    protected abstract IEnumerable<SearchResultItem> ReadResults(JsonElement root);

    protected static JsonElement.ArrayEnumerator ReadResultArray(JsonElement element, string name)
    {
        var value = SearchJson.Property(element, name);
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new SearchException("The search provider returned an invalid results array.", canFallBack: true);
        }

        return value.EnumerateArray();
    }

    protected virtual bool HasError(JsonElement root) => HasErrorValue(SearchJson.Property(root, "error"));

    protected static bool HasErrorValue(JsonElement value) =>
        SearchJson.String(value) is not null
        || SearchJson.String(value, "message") is not null
        || SearchJson.String(value, "msg") is not null
        || SearchJson.String(value, "detail") is not null
        || SearchJson.String(value, "error") is not null;

    private static JsonDocument ParseObject(string body)
    {
        const string InvalidJson = "The search provider returned an invalid JSON response.";
        try
        {
            var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
        }
        catch (JsonException)
        {
            throw new SearchException(InvalidJson, canFallBack: true);
        }

        throw new SearchException(InvalidJson, canFallBack: true);
    }
}
