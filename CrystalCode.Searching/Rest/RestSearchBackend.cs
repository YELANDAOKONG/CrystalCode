using System.Text.Json;

using CrystalCode.Plugins.Search;
using CrystalCode.Searching.Http;
using CrystalCode.Searching.Responses;

namespace CrystalCode.Searching.Rest;

/// <summary>Decodes the JSON response and renders the results mapped by a REST provider.</summary>
internal abstract class RestSearchBackend(SearchHttp http) : SearchBackend(http)
{
    protected sealed override string ReadResponse(string body)
    {
        using var document = ParseObject(body);
        var root = document.RootElement;
        if (HasError(root))
        {
            throw new PluginSearchException("The search provider returned an error.");
        }

        return SearchResultRenderer.Render(ReadResults(root));
    }

    protected abstract IEnumerable<SearchResultItem> ReadResults(JsonElement root);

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
            throw new PluginSearchException(InvalidJson);
        }

        throw new PluginSearchException(InvalidJson);
    }
}
