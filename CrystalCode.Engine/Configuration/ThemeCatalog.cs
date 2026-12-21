using System.Text.RegularExpressions;

using CrystalCode.Engine.Home;

namespace CrystalCode.Engine.Configuration;

/// <summary>
/// JSON or YAML theme files under <c>~/.crystal/themes/</c>. Themes are Home-only,
/// so a repository cannot change how the interface looks. Each file is an object
/// of color token names to Spectre style text; an object value groups tokens
/// under a prefix, so <c>{"approval": {"full": "red"}}</c> sets <c>approval.full</c>. The engine resolves inheritance and
/// variables. A front end decides what a color means.
/// </summary>
public static partial class ThemeCatalog
{
    public const string DefaultName = "default";

    /// <summary>
    /// The one theme file member that holds ranges instead of colors.
    /// </summary>
    public const string GaugesKey = "gauges";

    /// <summary>
    /// The theme file member that holds replacement colors for a terminal without
    /// truecolor. It has the same shape as the file itself, so <c>{"fallback256":
    /// {"accent": "lightsteelblue", "status": {"path": "blue"}}}</c> replaces
    /// <c>accent</c> and <c>status.path</c> there. Gauge rules are not replaced.
    /// </summary>
    public const string FallbackKey = "fallback256";

    /// <summary>
    /// Palettes the front end ships. <c>default</c> is the same as <c>dark</c>. A file with one of
    /// these names is ignored.
    /// </summary>
    public static IReadOnlyList<string> BuiltInNames { get; } = [DefaultName, "dark", "light"];

    public static bool IsBuiltIn(string name) => BuiltInNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the built-in spelling when <paramref name="name"/> matches a built-in theme
    /// ignoring case, otherwise the name unchanged.
    /// </summary>
    public static string Canonical(string name) =>
        BuiltInNames.FirstOrDefault(built => built.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;

    public const string InvalidNameText =
        "A theme name uses letters, digits, dot, dash, or underscore. The name 'reload' is reserved.";

    public static bool IsValidName(string name) =>
        !string.IsNullOrEmpty(name) && IsIdentifier(name)
        && !name.Equals("reload", StringComparison.OrdinalIgnoreCase);

    public static bool Exists(CrystalHome home, string name)
    {
        ArgumentNullException.ThrowIfNull(home);
        return IsBuiltIn(name) || FindPath(home, name) is not null;
    }

    public static IReadOnlyList<string> Names(CrystalHome home)
    {
        ArgumentNullException.ThrowIfNull(home);
        var names = new List<string>(BuiltInNames);
        if (Directory.Exists(home.ThemesDirectory))
        {
            names.AddRange(HomeCatalogFile.Enumerate(home.ThemesDirectory)
                .Select(static path => Path.GetFileNameWithoutExtension(path))
                .Where(static name => IsValidName(name) && !IsBuiltIn(name))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.OrdinalIgnoreCase));
        }

        return names;
    }

    /// <summary>
    /// Reads the color overrides of one theme file. A built-in theme has none.
    /// </summary>
    public static bool TryRead(
        CrystalHome home,
        string name,
        out IReadOnlyDictionary<string, string> colors,
        out string error) => TryRead(home, name, trueColor: true, out colors, out error);

    /// <summary>
    /// Like <see cref="TryRead(CrystalHome, string, out IReadOnlyDictionary{string, string}, out string)"/>.
    /// With <paramref name="trueColor"/> false, the file's <see cref="FallbackKey"/> colors replace the
    /// ones of the same name.
    /// </summary>
    public static bool TryRead(
        CrystalHome home,
        string name,
        bool trueColor,
        out IReadOnlyDictionary<string, string> colors,
        out string error) =>
        TryRead(home, name, trueColor, out _, out colors, out _, out error);

    /// <summary>
    /// Reads the gauge rules of one theme file, such as
    /// <c>{"gauges": {"context": [{"from": 80, "color": "red"}],
    /// "thinking": [{"match": "high", "color": "orange1"}]}}</c>. Each gauge
    /// is a list in priority order: the first rule that holds a value wins. A
    /// rule has <c>from</c> and <c>to</c> (numbers; the front end fills a missing end), or <c>match</c>
    /// (text or a list of texts, <c>*</c> for all), or <c>regex</c>. A built-in
    /// theme has none.
    /// </summary>
    public static bool TryReadGauges(
        CrystalHome home,
        string name,
        out IReadOnlyDictionary<string, IReadOnlyList<ThemeGaugeRule>> gauges,
        out string error) =>
        TryRead(home, name, true, out _, out _, out gauges, out error);

    /// <summary>Reads the entire chain once so colors and gauges use the same palette.</summary>
    public static bool TryRead(
        CrystalHome home, string name, bool trueColor, out string builtIn,
        out IReadOnlyDictionary<string, string> colors,
        out IReadOnlyDictionary<string, IReadOnlyList<ThemeGaugeRule>> gauges,
        out string error) =>
        ThemeReader.TryRead(home, name, trueColor, out builtIn, out colors, out gauges, out error);

    internal static bool IsIdentifier(string value) => NamePattern().IsMatch(value);

    internal static string? FindPath(CrystalHome home, string name) =>
        IsValidName(name) ? HomeCatalogFile.Find(home.ThemesDirectory, name) : null;

    [GeneratedRegex("^[A-Za-z0-9._-]+\\z")]
    private static partial Regex NamePattern();
}
