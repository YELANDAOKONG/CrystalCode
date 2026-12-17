using System.Text.Json;

namespace CrystalCode.Engine.Configuration;

internal static class ThemeGaugeReader
{
    private const int MaximumRules = 16;

    private const int MaximumMatches = 32;

    private const int MaximumPatternLength = 200;

    internal static bool TryReadRules(
        string theme,
        JsonProperty gauge,
        out IReadOnlyList<ThemeGaugeRule> rules,
        out string error)
    {
        var read = new List<ThemeGaugeRule>();
        rules = read;
        error = string.Empty;
        var label = "Theme " + theme + " gauge " + gauge.Name;
        if (gauge.Value.ValueKind != JsonValueKind.Array)
        {
            error = label + " must be a list of rules.";
            return false;
        }

        if (gauge.Value.GetArrayLength() > MaximumRules)
        {
            error = label + " has more than " + MaximumRules + " rules.";
            return false;
        }

        foreach (var item in gauge.Value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                error = label + " rules must be objects.";
                return false;
            }

            if (!TryReadRule(label, item, out var rule, out error))
            {
                return false;
            }

            read.Add(rule!);
        }

        return true;
    }

    private static bool TryReadRule(string label, JsonElement item, out ThemeGaugeRule? rule, out string error)
    {
        rule = null;
        error = string.Empty;
        double? from = null;
        double? to = null;
        var match = new List<string>();
        string? pattern = null;
        string? color = null;
        foreach (var member in item.EnumerateObject())
        {
            switch (member.Name)
            {
                case "from" or "to":
                    if (member.Value.ValueKind != JsonValueKind.Number
                        || !member.Value.TryGetDouble(out var number)
                        || !double.IsFinite(number))
                    {
                        error = label + " " + member.Name + " must be a number.";
                        return false;
                    }

                    if (member.Name == "from")
                    {
                        from = number;
                    }
                    else
                    {
                        to = number;
                    }

                    break;
                case "match":
                    if (!TryReadMatch(member.Value, match))
                    {
                        error = label + " match must be text or a list of 1 to " + MaximumMatches + " texts.";
                        return false;
                    }

                    break;
                case "regex":
                    if (member.Value.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(member.Value.GetString())
                        || member.Value.GetString()!.Length > MaximumPatternLength)
                    {
                        error = label + " regex must be text of 1 to " + MaximumPatternLength + " characters.";
                        return false;
                    }

                    pattern = member.Value.GetString();
                    break;
                case "color":
                    if (member.Value.ValueKind != JsonValueKind.String)
                    {
                        error = label + " color must be text.";
                        return false;
                    }

                    color = member.Value.GetString();
                    break;
                default:
                    error = label + " rule member " + member.Name
                        + " is not valid. Use from, to, match, regex, and color.";
                    return false;
            }
        }

        if (color is null)
        {
            error = label + " rules need a color.";
            return false;
        }

        var isValue = match.Count > 0 || pattern is not null;
        if (match.Count > 0 && pattern is not null)
        {
            error = label + " rules use match or regex, not both.";
            return false;
        }

        if (isValue && (from is not null || to is not null))
        {
            error = label + " rules use from and to, or match or regex, not both.";
            return false;
        }

        rule = new ThemeGaugeRule(from, to, match, pattern, color);
        return true;
    }

    private static bool TryReadMatch(JsonElement value, List<string> match)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            return AddMatch(value, match);
        }

        if (value.ValueKind != JsonValueKind.Array
            || value.GetArrayLength() is 0 or > MaximumMatches)
        {
            return false;
        }

        return value.EnumerateArray().All(item => AddMatch(item, match));
    }

    private static bool AddMatch(JsonElement item, List<string> match)
    {
        if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
        {
            return false;
        }

        match.Add(item.GetString()!.Trim());
        return true;
    }
}
