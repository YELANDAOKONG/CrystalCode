using System.Text.Json;

namespace CrystalCode.Searching.Providers.Responses;

internal static class SearchJson
{
    public static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value
            : default;

    public static IEnumerable<JsonElement> Array(JsonElement element, string name)
    {
        var value = Property(element, name);
        if (value.ValueKind == JsonValueKind.Array)
        {
            return value.EnumerateArray();
        }

        return [];
    }

    public static string? String(JsonElement element, string name) => String(Property(element, name));

    public static string? String(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { } text
            && !string.IsNullOrWhiteSpace(text)
            ? text.Trim()
            : null;

    public static IReadOnlyList<string> Highlights(JsonElement element, string name)
    {
        var value = Property(element, name);
        if (value.ValueKind == JsonValueKind.Array)
        {
            return value.EnumerateArray().Select(String).OfType<string>().ToArray();
        }

        return String(value) is { } text ? [text] : [];
    }
}
