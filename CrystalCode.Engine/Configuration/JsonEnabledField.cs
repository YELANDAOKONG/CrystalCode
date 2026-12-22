using System.Text.Json;
using System.Text.Json.Nodes;

using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Configuration;

/// <summary>
/// Reads and writes the <c>enabled</c> boolean on one JSON object.
/// Other properties stay in place. A value that is not a boolean is refused.
/// </summary>
internal static class JsonEnabledField
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    public static bool TryRead(string json, out bool enabled, out JsonObject? document, out string error)
    {
        enabled = true;
        document = null;
        error = string.Empty;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            error = "manifest is not valid JSON.";
            return false;
        }

        if (node is not JsonObject root)
        {
            error = "manifest must be an object.";
            return false;
        }

        document = root;
        if (!root.TryGetPropertyValue("enabled", out var value) || value is null)
        {
            return true;
        }

        if (value is not JsonValue jsonValue || !jsonValue.TryGetValue<bool>(out var flag))
        {
            document = null;
            error = "enabled must be true or false.";
            return false;
        }

        enabled = flag;
        return true;
    }

    public static bool Write(string path, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var changed = false;
        AtomicFile.UpdateText(
            path,
            json =>
            {
                if (json is null)
                {
                    throw new InvalidOperationException("The JSON manifest could not be read.");
                }

                if (!TryRead(json, out var current, out var document, out var error) || document is null)
                {
                    throw new InvalidOperationException(error);
                }

                if (current == enabled)
                {
                    return json;
                }

                changed = true;
                document["enabled"] = JsonValue.Create(enabled);
                return document.ToJsonString(Indented) + Environment.NewLine;
            },
            ownerOnly: false);
        return changed;
    }
}
