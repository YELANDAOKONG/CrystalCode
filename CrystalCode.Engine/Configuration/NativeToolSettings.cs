using System.Text.Json;

using CrystalCode.Plugins.Hooks;

namespace CrystalCode.Engine.Configuration;

internal static class NativeToolSettings
{
    private static readonly HashSet<string> KnownScopes = new(
        Enum.GetValues<PluginHttpPurpose>()
            .Select(purpose => JsonNamingPolicy.CamelCase.ConvertName(purpose.ToString())),
        StringComparer.Ordinal)
    {
        "child", "all"
    };

    public static IReadOnlyList<string>? ReadScopes(IEnumerable<string>? scopes)
    {
        if (scopes is null)
        {
            return null;
        }

        var values = scopes.Distinct(StringComparer.Ordinal).ToArray();
        if (values.Any(scope => !KnownScopes.Contains(scope)))
        {
            throw new InvalidOperationException("nativeToolScopes contains an unknown request scope.");
        }

        return Array.AsReadOnly(values);
    }

    public static bool Allows(HarnessSettings settings, PluginHttpPurpose purpose, bool child)
    {
        var scopes = settings.NativeToolScopes;
        if (scopes is null)
        {
            return purpose == PluginHttpPurpose.Turn;
        }

        var scope = child && purpose == PluginHttpPurpose.Turn
            ? "child"
            : JsonNamingPolicy.CamelCase.ConvertName(purpose.ToString());
        return scopes.Contains("all") || scopes.Contains(scope);
    }

    public static JsonElement? Read(JsonElement? value)
    {
        if (value is null or { ValueKind: JsonValueKind.Null })
        {
            return null;
        }

        if (value.Value.ValueKind != JsonValueKind.Array ||
            value.Value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.Object))
        {
            throw new InvalidOperationException("nativeTools must be an array of JSON objects.");
        }

        return value.Value.Clone();
    }
}
