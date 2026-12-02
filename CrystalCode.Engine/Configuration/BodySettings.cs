using System.Text.Json;
using System.Text.Json.Nodes;

namespace CrystalCode.Engine.Configuration;

/// <summary>
/// Reads and merges the <c>body</c> objects an operator sets on an endpoint or
/// a model. The host does not interpret the fields; an adapter merges the
/// effective object into each request body.
/// </summary>
internal static class BodySettings
{
    private static readonly string[] RemovedSampling = ["temperature", "topP", "top_p", "topK", "top_k"];

    public static JsonElement? Read(JsonElement? json, string location)
    {
        if (json is null || json.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        if (json.Value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException($"{location} body must be a JSON object.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in json.Value.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                throw new InvalidOperationException($"{location} body lists '{property.Name}' more than once.");
            }
        }

        return json.Value.Clone();
    }

    /// <summary>
    /// Rejects the sampling keys that model <c>options</c> used to carry, so an
    /// old file fails loading instead of silently losing its effect.
    /// </summary>
    public static void RejectRemovedSampling(JsonElement? options, string location)
    {
        if (options is not { ValueKind: JsonValueKind.Object } fields)
        {
            return;
        }

        foreach (var property in fields.EnumerateObject())
        {
            if (RemovedSampling.Contains(property.Name, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"{location} options no longer support '{property.Name}'. "
                    + "Remove it, or send the field through the body object.");
            }
        }
    }

    /// <summary>
    /// Deep-merges <paramref name="overlay"/> onto <paramref name="baseline"/>.
    /// A null in the overlay stays in the result so it can still remove a field
    /// the adapter writes.
    /// </summary>
    public static JsonElement? Merge(JsonElement? baseline, JsonElement? overlay)
    {
        if (overlay is null)
        {
            return baseline;
        }

        if (baseline is null)
        {
            return overlay;
        }

        var target = JsonNode.Parse(baseline.Value.GetRawText())!.AsObject();
        MergeInto(target, overlay.Value);
        return JsonSerializer.SerializeToElement(target);
    }

    private static void MergeInto(JsonObject target, JsonElement overlay)
    {
        foreach (var property in overlay.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object && target[property.Name] is JsonObject existing)
            {
                MergeInto(existing, property.Value);
            }
            else if (property.Value.ValueKind == JsonValueKind.Object)
            {
                // Keep the overlay's nulls: they stay as removals for the request
                // overlay, but are not written into a provider body as null fields.
                var created = new JsonObject();
                target[property.Name] = created;
                MergeInto(created, property.Value);
            }
            else
            {
                target[property.Name] = JsonNode.Parse(property.Value.GetRawText());
            }
        }
    }
}
