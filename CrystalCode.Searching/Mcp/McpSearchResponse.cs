using System.Text.Json;

using CrystalCode.Plugins.Search;

namespace CrystalCode.Searching.Mcp;

/// <summary>Reads result text from a JSON-RPC response or an event stream.</summary>
internal static class McpSearchResponse
{
    public static string Read(string body)
    {
        var foundEmptyResult = false;
        foreach (var candidate in Candidates(body))
        {
            if (!candidate.StartsWith('{'))
            {
                continue;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(candidate);
            }
            catch (JsonException)
            {
                continue;
            }

            using (document)
            {
                var root = document.RootElement;
                if (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
                {
                    throw ProviderError();
                }

                if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (result.TryGetProperty("isError", out var isError) && isError.ValueKind == JsonValueKind.True)
                {
                    throw ProviderError();
                }

                if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                {
                    var text = ReadTextItems(content);
                    if (text.Length > 0)
                    {
                        return text;
                    }

                    foundEmptyResult = true;
                }
            }
        }

        return foundEmptyResult
            ? string.Empty
            : throw new PluginSearchException("The search provider returned an invalid MCP response.");
    }

    private static IEnumerable<string> Candidates(string body)
    {
        yield return body.Trim();
        foreach (var line in body.Split('\n'))
        {
            var trimmedLine = line.Trim();
            if (trimmedLine.StartsWith("data:", StringComparison.Ordinal))
            {
                yield return trimmedLine["data:".Length..].Trim();
            }
        }
    }

    private static string ReadTextItems(JsonElement content)
    {
        var parts = new List<string>();
        foreach (var item in content.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("text", out var value)
                && value.ValueKind == JsonValueKind.String
                && value.GetString() is { } text
                && !string.IsNullOrWhiteSpace(text))
            {
                parts.Add(text);
            }
        }

        return string.Join("\n", parts);
    }

    private static PluginSearchException ProviderError() =>
        new("The search provider returned an error.");
}
