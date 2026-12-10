using CrystalCode.Plugins.Search;

namespace CrystalCode.Engine.Tools.Web;

/// <summary>
/// Reads and validates one model-generated websearch argument object.
/// </summary>
internal static class WebSearchArguments
{
    private static readonly string[] AllowedProperties = ["query", "numResults", "effort", "maxCharacters"];

    private static readonly string[] Efforts = ["auto", "fast", "deep"];

    public static bool TryRead(string json, out PluginSearchRequest query, out string? error)
    {
        query = null!;
        if (!WebArguments.TryOpen(json, out var root, out var document, out error))
        {
            return false;
        }

        using (document)
        {
            if (!WebArguments.TryRejectUnknown(root, AllowedProperties, out error)
                || !WebArguments.TryReadRequiredString(root, "query", out var text, out error)
                || !WebArguments.TryReadBoundedInt(
                    root,
                    "numResults",
                    WebLimits.DefaultResultCount,
                    WebLimits.MaximumResultCount,
                    out var numResults,
                    out error)
                || !WebArguments.TryReadEnum(root, "effort", Efforts[0], Efforts, out var effort, out error)
                || !WebArguments.TryReadOptionalBoundedInt(
                    root,
                    "maxCharacters",
                    WebLimits.MaximumCharacters,
                    out var maxCharacters,
                    out error))
            {
                return false;
            }

            query = new PluginSearchRequest(text, numResults, effort, maxCharacters);
            return true;
        }
    }
}
