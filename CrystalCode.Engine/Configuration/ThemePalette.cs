namespace CrystalCode.Engine.Configuration;

internal static class ThemePalette
{
    internal static bool TryExpand(Dictionary<string, string> palette, Dictionary<string, string> styles,
        Dictionary<string, IReadOnlyList<ThemeGaugeRule>> gauges, out string error)
    {
        error = string.Empty;
        foreach (var key in palette.Keys.ToArray())
        {
            var path = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var current = key;
            while (true)
            {
                if (!path.Add(current))
                {
                    error = "Theme palette cycle  $" + current;
                    return false;
                }

                if (!palette.TryGetValue(current, out var value))
                {
                    error = "Unknown theme palette variable  $" + current;
                    return false;
                }

                if (value.Length == 0 || value.Any(char.IsWhiteSpace))
                {
                    error = "Theme palette needs a single color  $" + current;
                    return false;
                }

                if (value.StartsWith('$'))
                {
                    current = value[1..];
                    continue;
                }

                foreach (var alias in path)
                {
                    palette[alias] = value;
                }
                break;
            }
        }

        foreach (var (key, value) in styles)
        {
            if (!Expand(value, palette, out var style, out error))
            {
                return false;
            }

            styles[key] = style;
        }

        foreach (var (name, rules) in gauges)
        {
            var expanded = new List<ThemeGaugeRule>();
            foreach (var rule in rules)
            {
                if (!Expand(rule.Color, palette, out var style, out error))
                {
                    return false;
                }

                expanded.Add(rule with { Color = style });
            }

            gauges[name] = expanded;
        }

        return true;
    }

    private static bool Expand(string value, Dictionary<string, string> palette, out string style, out string error)
    {
        style = value;
        error = string.Empty;
        if (!value.Contains('$'))
        {
            return true;
        }

        var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < parts.Length; index++)
        {
            var token = parts[index];
            if (!token.StartsWith('$'))
            {
                continue;
            }

            if (!palette.TryGetValue(token[1..], out var color))
            {
                error = "Unknown theme palette variable  " + token;
                return false;
            }

            parts[index] = color;
        }

        style = string.Join(' ', parts);
        return true;
    }
}
