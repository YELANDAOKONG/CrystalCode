using Spectre.Console;

namespace CrystalCode.Display.Paint;

internal static class ThemeBackgrounds
{
    private static readonly string[] Local =
    [
        "cardBg", "statusBg", "composerBg", "sidebarBg", "selectedBg",
        "codeBg", "diffAddedBg", "diffRemovedBg", "diffAddedWord", "diffRemovedWord"
    ];

    private static readonly string[] Optional =
    [
        "userBg", "assistantBg", "thinkingBg", "toolBg", "resultBg", "errorBg",
        "approvalBg", "inlineCodeBg", "selectionBg"
    ];

    internal static bool IsLocal(string name) =>
        Local.Contains(name, StringComparer.OrdinalIgnoreCase) || Optional.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal static bool Resolve(Dictionary<string, string> palette, HashSet<string> supplied, out string error)
    {
        foreach (var key in Local.Prepend("bg").Concat(Optional.Where(palette.ContainsKey)))
        {
            if (key != "bg" && !supplied.Contains(key))
            {
                palette[key] = palette["bg"];
            }

            var value = palette[key];
            var style = Style.Parse(value);
            if (style.Decoration != Decoration.None || style.Background != Color.Default
                || value.Any(char.IsWhiteSpace)
                || (style.Foreground == Color.Default && !value.Equals("default", StringComparison.OrdinalIgnoreCase)))
            {
                error = "Invalid theme color  " + (key == "bg" ? "bg (background)" : key) + " must be a single color";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }

    // Spectre collapses "on default" into an inherited background in nested markup.
    // Carry terminal transparency through widget rasterization as an unused RGB
    // color and remove it before any segment reaches the terminal.
    internal static Color? TransparencyMarker(
        IReadOnlyDictionary<string, string> palette,
        IEnumerable<string> status,
        IEnumerable<GaugeRule> gauges)
    {
        var backgrounds = Local.Prepend("bg").Concat(Optional.Where(palette.ContainsKey)).Select(key => Style.Parse(palette[key]).Foreground).ToHashSet();
        if (backgrounds.Count < 2 || !backgrounds.Contains(Color.Default))
        {
            return null;
        }

        var used = palette.Values.Concat(status).Concat(gauges.Select(rule => rule.Style))
            .Select(Style.Parse)
            .SelectMany(style => new[] { style.Foreground, style.Background })
            .ToHashSet();
        for (var rgb = 1; rgb <= 0xffffff; rgb++)
        {
            var candidate = new Color((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("No unused theme color available.");
    }
}
