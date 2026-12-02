using System.Text.Json;
using System.Text.Json.Nodes;

namespace CrystalCode.Providers.Protocol;

/// <summary>
/// Applies the operator's <c>body</c> object to a request the codec already wrote.
/// </summary>
internal static class RequestBodyOverlay
{
    /// <summary>
    /// Merges <paramref name="overlay"/> into the JSON object in <paramref name="body"/>.
    /// Objects merge by key, any other value replaces the codec's value, and
    /// a null removes the key.
    /// </summary>
    public static byte[] Apply(byte[] body, JsonElement? overlay)
    {
        if (overlay is not { ValueKind: JsonValueKind.Object } fields)
        {
            return body;
        }

        var root = JsonNode.Parse(body) as JsonObject
            ?? throw new InvalidOperationException("The request body is not a JSON object.");
        Merge(root, fields);
        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    private static void Merge(JsonObject target, JsonElement overlay)
    {
        foreach (var property in overlay.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                target.Remove(property.Name);
            }
            else if (property.Value.ValueKind == JsonValueKind.Object)
            {
                // A null below a key the codec did not write has nothing to
                // remove and must not reach the provider.
                if (target[property.Name] is not JsonObject existing)
                {
                    existing = new JsonObject();
                    target[property.Name] = existing;
                }

                Merge(existing, property.Value);
            }
            else
            {
                target[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }
    }
}
