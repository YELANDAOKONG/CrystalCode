using System.Text.Json;

using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Configuration;

internal static class ThemeReader
{
    /// <summary>Reads the entire chain once so colors and gauges use the same palette.</summary>
    internal static bool TryRead(
        CrystalHome home, string name, bool trueColor, out string builtIn,
        out IReadOnlyDictionary<string, string> colors,
        out IReadOnlyDictionary<string, IReadOnlyList<ThemeGaugeRule>> gauges,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(home);
        var styles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rules = new Dictionary<string, IReadOnlyList<ThemeGaugeRule>>(StringComparer.OrdinalIgnoreCase);
        var palette = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        colors = styles;
        gauges = rules;
        builtIn = ThemeCatalog.DefaultName;
        error = string.Empty;
        var chain = new Stack<(string Name, JsonElement Root)>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (!ThemeCatalog.IsBuiltIn(name))
        {
            if (!ThemeCatalog.Exists(home, name))
            {
                error = "Theme not found  " + name;
                return false;
            }

            if (!visited.Add(name) || visited.Count > 32)
            {
                error = "Theme inheritance cycle or more than 32 files  " + name;
                return false;
            }

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(ThemeCatalog.PathFor(home, name)), HomeJson.ProviderCatalogReadOptions);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    error = "Theme " + name + " must be a JSON object.";
                    return false;
                }

                chain.Push((name, root.Clone()));
                var parent = ThemeCatalog.DefaultName;
                foreach (var property in root.EnumerateObject())
                {
                    if (!property.Name.Equals("extends", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (property.Value.ValueKind != JsonValueKind.String || !ThemeCatalog.IsValidName(property.Value.GetString()!))
                    {
                        error = "Theme " + name + " extends must be a theme name.";
                        return false;
                    }

                    parent = property.Value.GetString()!;
                }

                name = parent;
            }
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                error = "Theme " + name + " cannot be read  " + exception.Message;
                return false;
            }
        }

        builtIn = ThemeCatalog.Canonical(name);
        foreach (var (file, root) in chain)
        {
            if (!ReadLayer(file, root, false, styles, rules, palette, out error))
            {
                return false;
            }

            if (!trueColor)
            {
                foreach (var property in root.EnumerateObject())
                {
                    if (property.Name.Equals(ThemeCatalog.FallbackKey, StringComparison.OrdinalIgnoreCase)
                        && !ReadLayer(file, property.Value, true, styles, rules, palette, out error))
                    {
                        return false;
                    }
                }
            }
        }

        return ThemePalette.TryExpand(palette, styles, rules, out error);
    }

    private static bool ReadLayer(string name, JsonElement source, bool fallback,
        Dictionary<string, string> styles, Dictionary<string, IReadOnlyList<ThemeGaugeRule>> rules,
        Dictionary<string, string> palette, out string error)
    {
        if (source.ValueKind != JsonValueKind.Object)
        {
            error = "Theme " + name + " " + ThemeCatalog.FallbackKey + " must be an object.";
            return false;
        }

        if (!TryReadColors(name, source, styles, !fallback, out error))
        {
            return false;
        }

        foreach (var property in source.EnumerateObject())
        {
            var variables = property.Name.Equals("palette", StringComparison.OrdinalIgnoreCase);
            if (!variables && (fallback || !property.Name.Equals(ThemeCatalog.GaugesKey, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.Object)
            {
                error = "Theme " + name + " " + property.Name + " must be an object.";
                return false;
            }

            foreach (var item in property.Value.EnumerateObject())
            {
                if (variables)
                {
                    if (!ThemeCatalog.IsIdentifier(item.Name) || item.Value.ValueKind != JsonValueKind.String)
                    {
                        error = "Theme " + name + " needs named palette colors.";
                        return false;
                    }

                    palette[item.Name] = item.Value.GetString()!.Trim();
                }
                else
                {
                    if (!ThemeGaugeReader.TryReadRules(name, item, out var entries, out error))
                    {
                        return false;
                    }

                    rules[item.Name] = entries;
                }
            }
        }

        return true;
    }

    private static bool TryReadColors(
        string name,
        JsonElement source,
        Dictionary<string, string> read,
        bool skipFallback,
        out string error)
    {
        error = string.Empty;
        foreach (var property in source.EnumerateObject())
        {
            if (property.Name.Equals(ThemeCatalog.GaugesKey, StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("palette", StringComparison.OrdinalIgnoreCase)
                || property.Name.Equals("extends", StringComparison.OrdinalIgnoreCase)
                || skipFallback && property.Name.Equals(ThemeCatalog.FallbackKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.Object)
            {
                // One level of grouping, such as "approval": { "full": "red" }, reads as "approval.full".
                foreach (var member in property.Value.EnumerateObject())
                {
                    var key = property.Name + "." + member.Name;
                    if (member.Value.ValueKind != JsonValueKind.String)
                    {
                        error = "Theme " + name + " color " + key + " must be text.";
                        return false;
                    }

                    read[key] = member.Value.GetString()!;
                }

                continue;
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                error = "Theme " + name + " color " + property.Name + " must be text.";
                return false;
            }

            var token = property.Name.Equals("background", StringComparison.OrdinalIgnoreCase) ? "bg" : property.Name;
            read[token] = property.Value.GetString()!;
        }

        return true;
    }
}
