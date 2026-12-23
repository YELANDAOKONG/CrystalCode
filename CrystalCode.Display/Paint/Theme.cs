using System.Text.RegularExpressions;

using Spectre.Console;

namespace CrystalCode.Display.Paint;

/// <summary>
/// Spectre color tokens for the session shell.
/// Mineral, one accent, no Demo rainbow chrome. The built-in palette is the
/// default; <see cref="TryApply"/> swaps in operator overrides for the process.
/// </summary>
public static class Theme
{
    // These styles are optional because the same role can have different
    // defaults in a live panel, a collapsed header and a regular card.
    private static readonly HashSet<string> SemanticStyles = new(StringComparer.OrdinalIgnoreCase)
    {
        "userBorder", "assistant", "thinkingBorder", "toolBorder", "resultBorder",
        "errorBorder", "approvalBorder", "composerBorder", "placeholder", "prompt",
        "sidebarBorder", "sidebarHeading", "link", "quote", "inlineCode", "disabled", "focused"
    };

    internal static string Semantic(string name, string fallback) => _current.GetValueOrDefault(name, fallback);

    public static string Background => Bg;

    internal static Color? TransparencyMarker { get; private set; }

    public static string Bg => Get("bg");
    public static string CardBg => Get("cardBg");
    public static string StatusBg => Get("statusBg");
    public static string ComposerBg => Get("composerBg");
    public static string SidebarBg => Get("sidebarBg");
    public static string SelectedBg => Get("selectedBg");

    private static readonly IReadOnlyDictionary<string, string> DefaultPalette = CreateDark();

    private static IReadOnlyDictionary<string, string> CreateDark() =>
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bg"] = "default",
            ["cardBg"] = "default",
            ["statusBg"] = "default",
            ["composerBg"] = "default",
            ["sidebarBg"] = "default",
            ["selectedBg"] = "default",
            ["chrome"] = "grey50",
            ["rule"] = "grey27",
            ["user"] = "grey84",
            ["image"] = "darkseagreen",
            ["thinking"] = "grey46",
            ["tool"] = "grey62",
            ["ok"] = "darkseagreen",
            ["fail"] = "indianred",
            ["work"] = "lightsteelblue",
            ["plan"] = "tan",
            ["custom"] = "orchid",
            ["review"] = "lightsteelblue",
            ["selected"] = "bold lightsteelblue",
            ["heading"] = "bold lightsteelblue",
            ["code"] = "grey74",
            ["codeBg"] = "default",
            ["syntax.keyword"] = "lightsteelblue",
            ["syntax.string"] = "darkseagreen",
            ["syntax.number"] = "tan",
            ["syntax.comment"] = "grey70",
            ["syntax.type"] = "paleturquoise1",
            ["syntax.function"] = "wheat1",
            ["syntax.operator"] = "grey84",
            ["syntax.punctuation"] = "grey74",
            ["diffAdded"] = "darkseagreen",
            ["diffRemoved"] = "indianred",
            ["diffAddedBg"] = "default",
            ["diffRemovedBg"] = "default",
            ["diffAddedWord"] = "default",
            ["diffRemovedWord"] = "default",
            ["warning"] = "tan",
            ["approval.plan"] = "grey50",
            ["approval.default"] = "grey50",
            ["approval.edit"] = "grey50",
            ["approval.review"] = "grey50",
            ["approval.audit"] = "grey50",
            ["approval.full"] = "darkorange",
            ["muted"] = "grey42",
            ["accent"] = "lightsteelblue"
        };

    private static readonly IReadOnlyDictionary<string, string> LightPalette =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bg"] = "default",
            ["cardBg"] = "default",
            ["statusBg"] = "default",
            ["composerBg"] = "default",
            ["sidebarBg"] = "default",
            ["selectedBg"] = "default",
            ["chrome"] = "#6b7280",
            ["rule"] = "#d1d5db",
            ["user"] = "#1f2937",
            ["image"] = "#4d7c5f",
            ["thinking"] = "#8b929c",
            ["tool"] = "#4b5563",
            ["ok"] = "#4d7c5f",
            ["fail"] = "#b4534f",
            ["work"] = "#4a6a94",
            ["plan"] = "#a9753a",
            ["custom"] = "#8660a6",
            ["review"] = "#4a6a94",
            ["selected"] = "bold #4a6a94",
            ["heading"] = "bold #4a6a94",
            ["code"] = "#374151",
            ["codeBg"] = "default",
            ["syntax.keyword"] = "#355880",
            ["syntax.string"] = "#356443",
            ["syntax.number"] = "#805323",
            ["syntax.comment"] = "#59616d",
            ["syntax.type"] = "#23646b",
            ["syntax.function"] = "#704b83",
            ["syntax.operator"] = "#374151",
            ["syntax.punctuation"] = "#4b5563",
            ["diffAdded"] = "#4d7c5f",
            ["diffRemoved"] = "#b4534f",
            ["diffAddedBg"] = "default",
            ["diffRemovedBg"] = "default",
            ["diffAddedWord"] = "default",
            ["diffRemovedWord"] = "default",
            ["warning"] = "#a9753a",
            ["approval.plan"] = "#6b7280",
            ["approval.default"] = "#6b7280",
            ["approval.edit"] = "#6b7280",
            ["approval.review"] = "#6b7280",
            ["approval.audit"] = "#6b7280",
            ["approval.full"] = "#c2570c",
            ["muted"] = "#9ca3af",
            ["accent"] = "#4a6a94"
        };

    private const int MaximumGaugeRules = 16;

    private const string ContextGauge = "context";

    private static readonly string[] PercentGauges =
        [ContextGauge, "session-cache-hit-rate", "session-cache-miss-rate", "request-cache-hit-rate", "request-cache-miss-rate"];

    private const string StatusPrefix = "status.";

    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(100);

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<GaugeMatcher>> NoGauges =
        new Dictionary<string, IReadOnlyList<GaugeMatcher>>(StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, string> _current = DefaultPalette;

    private static IReadOnlyDictionary<string, IReadOnlyList<GaugeMatcher>> _gauges = NoGauges;

    private static readonly IReadOnlyDictionary<string, string> NoStatus =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, string> _status = NoStatus;

    /// <summary>
    /// Selects a built-in palette with transparent backgrounds.
    /// </summary>
    public static bool TryUseBuiltIn(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        switch (name.ToLowerInvariant())
        {
            case "default":
            case "dark":
                TransparencyMarker = null;
                _current = DefaultPalette;
                _gauges = NoGauges;
                _status = NoStatus;
                return true;
            case "light":
                TransparencyMarker = null;
                _current = LightPalette;
                _gauges = NoGauges;
                _status = NoStatus;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Token names a theme file may set.
    /// </summary>
    public static IReadOnlyCollection<string> TokenNames => DefaultPalette.Keys.ToArray();

    /// <summary>
    /// Status-bar items a theme file may color one by one, as members of its <c>status</c> object.
    /// An item the theme leaves unset keeps the color the status bar gave it before.
    /// </summary>
    public static IReadOnlyList<string> StatusItems { get; } =
    [
        "input", "output", "total", "path", "tools", "elapsed", "agents-running", "scrollbar", "scrollbar-thumb",
        "session-cache-input", "session-cache-hit-rate", "session-cache-read", "session-cache-write", "session-cache-miss",
        "session-cache-miss-rate", "token-estimator", "streaming-token-estimate", "context-compaction-headroom",
        "request-cache-input", "request-cache-hit-rate", "request-cache-read", "request-cache-write",
        "request-cache-miss", "request-cache-miss-rate", "attachment-upload-reuse", "turn-model-budget",
        "turn-tool-budget", "bash-running", "todo-progress", "request-first-token", "request-output-rate"
    ];

    /// <summary>
    /// True when the terminal shows 24-bit color. Terminal.app and some multiplexers report 256 colors,
    /// where a theme can name its own replacements.
    /// </summary>
    public static bool TrueColor =>
        AnsiConsole.Profile.Capabilities.ColorSystem == ColorSystem.TrueColor;

    public static string Chrome => Get("chrome");

    public static string Rule => Get("rule");

    public static string User => Get("user");

    public static string Image => Get("image");

    public static string Thinking => Get("thinking");

    public static string Tool => Get("tool");

    public static string Ok => Get("ok");

    public static string Fail => Get("fail");

    public static string Work => Get("work");

    public static string Plan => Get("plan");

    public static string Custom => Get("custom");

    public static string Review => Get("review");

    public static string Selected => Get("selected");

    public static string Heading => Get("heading");

    public static string Code => Get("code");

    public static string CodeBg => Get("codeBg");

    public static string SyntaxKeyword => Get("syntax.keyword");

    public static string SyntaxString => Get("syntax.string");

    public static string SyntaxNumber => Get("syntax.number");

    public static string SyntaxComment => Get("syntax.comment");

    public static string SyntaxType => Get("syntax.type");

    public static string SyntaxFunction => Get("syntax.function");

    public static string SyntaxOperator => Get("syntax.operator");

    public static string SyntaxPunctuation => Get("syntax.punctuation");

    internal static bool IsSyntaxKind(string? kind) => kind is
        "keyword" or "string" or "number" or "comment" or "type" or "function" or "operator" or "punctuation";

    public static string ForSyntax(string kind) => IsSyntaxKind(kind) ? Get("syntax." + kind) : Code;

    public static string DiffAdded => Get("diffAdded");

    public static string DiffRemoved => Get("diffRemoved");

    /// <summary>Background of a whole added line.</summary>
    public static string DiffAddedBg => Get("diffAddedBg");

    /// <summary>Background of a whole removed line.</summary>
    public static string DiffRemovedBg => Get("diffRemovedBg");

    /// <summary>Background of the changed words inside an added line.</summary>
    public static string DiffAddedWord => Get("diffAddedWord");

    /// <summary>Background of the changed words inside a removed line.</summary>
    public static string DiffRemovedWord => Get("diffRemovedWord");

    public static string Warning => Get("warning");

    public static string ApprovalPlan => Get("approval.plan");

    public static string ApprovalDefault => Get("approval.default");

    public static string ApprovalEdit => Get("approval.edit");

    public static string ApprovalReview => Get("approval.review");

    public static string ApprovalAudit => Get("approval.audit");

    public static string ApprovalFull => Get("approval.full");

    /// <summary>
    /// Color for an approval-mode label such as <c>Full</c>. Unknown labels use <see cref="Chrome"/>.
    /// </summary>
    public static string ForApproval(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        return label.ToLowerInvariant() switch
        {
            "plan" => ApprovalPlan,
            "default" => ApprovalDefault,
            "edit" => ApprovalEdit,
            "review" => ApprovalReview,
            "audit" => ApprovalAudit,
            "full" => ApprovalFull,
            _ => Chrome
        };
    }

    /// <summary>
    /// One gauge per approval reviewer status field, named like the field.
    /// </summary>
    public static IReadOnlyList<string> ReviewerGaugeNames { get; } =
    [
        "approval-provider", "approval-model", "approval-thinking", "approval-tier", "approval-speed",
        "approval-context",
        "extended-provider", "extended-model", "extended-thinking", "extended-tier", "extended-speed",
        "extended-context",
        "extended-trigger", "extended-primary"
    ];

    /// <summary>
    /// Gauge names a theme file may set ranges for.
    /// </summary>
    public static IReadOnlyCollection<string> GaugeNames { get; } =
        [.. PercentGauges, "thinking", "tier", "speed", "model", "context-window", "prompt-set", "mode", "provider",
            "topic", "agents", "token-estimator", "context-compaction-headroom", .. ReviewerGaugeNames];

    /// <summary>
    /// Style for a context usage percentage. A theme's <c>context</c> rules
    /// are tried in order and the first one holding the value wins; a value
    /// that no rule holds uses <see cref="Chrome"/>. Without rules, 60 and
    /// above is <see cref="Warning"/> and 80 and above is <see cref="Fail"/>.
    /// </summary>
    public static string ForContext(double percent)
    {
        if (_gauges.TryGetValue(ContextGauge, out var matchers))
        {
            return matchers.FirstOrDefault(matcher => matcher.Holds(percent))?.Style ?? Chrome;
        }

        return percent >= 80 ? Fail : percent >= 60 ? Warning : Chrome;
    }

    /// <summary>
    /// Style for a status-bar value such as a thinking gear. <paramref name="gauge"/>
    /// is <c>thinking</c>, <c>tier</c>, <c>speed</c>, <c>model</c>,
    /// <c>context-window</c>, <c>prompt-set</c>, <c>mode</c>, or
    /// <c>provider</c>. A <c>context-window</c>
    /// from/to rule tests <paramref name="number"/>, the window in tokens. The first rule of the
    /// theme's gauge that holds <paramref name="value"/> wins; otherwise, and
    /// without rules, the style is <paramref name="fallback"/>, or
    /// <see cref="Chrome"/> when that is null.
    /// </summary>
    public static string ForValue(string gauge, string value, string? fallback = null, double? number = null)
    {
        ArgumentNullException.ThrowIfNull(gauge);
        ArgumentNullException.ThrowIfNull(value);
        var none = fallback ?? Chrome;
        return _gauges.TryGetValue(gauge, out var matchers)
            ? matchers.FirstOrDefault(matcher => matcher.Holds(value, number))?.Style ?? none
            : none;
    }

    /// <summary>
    /// Style for a reviewer field value. When the theme sets rules for
    /// <paramref name="gauge"/>, only those rules apply. Otherwise the rules of
    /// <paramref name="sharedGauge"/> apply, which the main status line also
    /// uses, or <see cref="Chrome"/> when there is none.
    /// </summary>
    public static string ForReviewerValue(string gauge, string? sharedGauge, string value)
    {
        ArgumentNullException.ThrowIfNull(gauge);
        ArgumentNullException.ThrowIfNull(value);
        if (_gauges.ContainsKey(gauge) || sharedGauge is null)
        {
            return ForValue(gauge, value);
        }

        return ForValue(sharedGauge, value);
    }

    public static string Muted => Get("muted");

    public static string Accent => Get("accent");

    /// <summary>
    /// True when the theme colors <paramref name="item"/>, one of <see cref="StatusItems"/>.
    /// </summary>
    public static bool HasStatusColor(string item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _status.ContainsKey(item);
    }

    /// <summary>
    /// Color of a status-bar item, or <paramref name="fallback"/> when the theme does not set it.
    /// </summary>
    public static string ForStatus(string item, string fallback)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(fallback);
        return _status.TryGetValue(item, out var color) ? color : fallback;
    }

    /// <summary>
    /// Replaces the palette with the defaults overlaid by <paramref name="colors"/>.
    /// Nothing changes when any entry is unknown or is not a Spectre style,
    /// so markup built from a token cannot be broken by a theme file.
    /// </summary>
    public static bool TryApply(IReadOnlyDictionary<string, string> colors, out string error) =>
        TryApply(colors, new Dictionary<string, IReadOnlyList<GaugeRule>>(), out error);

    /// <summary>
    /// Like <see cref="TryApply(IReadOnlyDictionary{string, string}, out string)"/>, and also
    /// sets gauge ranges. Nothing changes when a gauge or range is invalid.
    /// </summary>
    public static bool TryApply(
        IReadOnlyDictionary<string, string> colors,
        IReadOnlyDictionary<string, IReadOnlyList<GaugeRule>> gauges,
        out string error) => TryApply("default", colors, gauges, out error);

    internal static bool TryApply(
        string builtIn,
        IReadOnlyDictionary<string, string> colors,
        IReadOnlyDictionary<string, IReadOnlyList<GaugeRule>> gauges,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(colors);
        ArgumentNullException.ThrowIfNull(gauges);
        error = string.Empty;
        var basis = builtIn == "light" ? LightPalette : DefaultPalette;
        var next = new Dictionary<string, string>(basis, StringComparer.OrdinalIgnoreCase);
        var nextStatus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var supplied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (token, value) in colors)
        {
            var name = token.Equals("background", StringComparison.OrdinalIgnoreCase) ? "bg" : token;
            supplied.Add(name);
            if (name.StartsWith(StatusPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var item = name[StatusPrefix.Length..];
                if (!StatusItems.Contains(item, StringComparer.OrdinalIgnoreCase))
                {
                    error = "Unknown theme color  " + name;
                    return false;
                }

                if (!IsStyle(value))
                {
                    error = "Invalid theme color  " + name;
                    return false;
                }

                nextStatus[item] = value.Trim();
                continue;
            }

            if (!DefaultPalette.ContainsKey(name) && !SemanticStyles.Contains(name) && !ThemeBackgrounds.IsLocal(name))
            {
                error = "Unknown theme color  " + name;
                return false;
            }

            if (!IsStyle(value))
            {
                error = "Invalid theme color  " + name;
                return false;
            }

            next[name] = value.Trim();
        }

        if (!ThemeBackgrounds.Resolve(next, supplied, out error))
        {
            return false;
        }

        if (next.TryGetValue("inlineCodeBg", out var inlineBackground))
        {
            var inline = next.GetValueOrDefault("inlineCode", next["code"]);
            if (HasBackground(inline) || !Style.TryParse(inline + " on " + inlineBackground, out _))
            {
                error = "Invalid theme color  inlineCode must combine with inlineCodeBg";
                return false;
            }
        }

        // Code blocks are drawn as "[code on codeBg]". Neither token can carry
        // its own background or the combined style would be ambiguous.
        if (HasBackground(next["code"]) || HasBackground(next["codeBg"])
            || !Style.TryParse(next["code"] + " on " + next["codeBg"], out _))
        {
            error = "Invalid theme color  code and codeBg must combine as a foreground on a background";
            return false;
        }

        foreach (var (foreground, background) in new[]
        {
            ("diffAdded", "diffAddedBg"), ("diffAdded", "diffAddedWord"),
            ("diffRemoved", "diffRemovedBg"), ("diffRemoved", "diffRemovedWord")
        })
        {
            if (HasBackground(next[foreground]) || HasBackground(next[background])
                || !Style.TryParse(next[foreground] + " on " + next[background], out _))
            {
                error = "Invalid theme color  " + foreground + " and " + background
                    + " must combine as a foreground on a background";
                return false;
            }
        }

        if (!TryReadGauges(gauges, out var nextGauges, out error))
        {
            return false;
        }

        var marker = ThemeBackgrounds.TransparencyMarker(next, nextStatus.Values, gauges.Values.SelectMany(rules => rules));
        var fill = PaintColor(next["selectedBg"], marker);
        if (supplied.Contains("selectedBg"))
        {
            var selected = Style.Parse(next["selected"]);
            var foreground = WidgetPaint.StyleToken(new Style(selected.Foreground, decoration: selected.Decoration));
            next["selected"] = (foreground + " on " + fill).Trim();
        }
        else if (fill != "default" && !HasBackground(next["selected"]))
        {
            next["selected"] += " on " + fill;
        }

        TransparencyMarker = marker;
        _current = next;
        _gauges = nextGauges;
        _status = nextStatus;
        return true;
    }

    public static void Reset()
    {
        TransparencyMarker = null;
        _current = DefaultPalette;
        _gauges = NoGauges;
        _status = NoStatus;
    }

    private static bool TryReadGauges(
        IReadOnlyDictionary<string, IReadOnlyList<GaugeRule>> gauges,
        out IReadOnlyDictionary<string, IReadOnlyList<GaugeMatcher>> next,
        out string error)
    {
        error = string.Empty;
        next = NoGauges;
        var read = new Dictionary<string, IReadOnlyList<GaugeMatcher>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, rules) in gauges)
        {
            if (!GaugeNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                error = "Unknown theme gauge  " + name;
                return false;
            }

            if (rules.Count > MaximumGaugeRules)
            {
                error = "Invalid theme gauge  " + name + " has more than " + MaximumGaugeRules + " rules";
                return false;
            }

            var kind = PercentGauges.Contains(name, StringComparer.OrdinalIgnoreCase)
                ? GaugeKind.Percent
                : name.Equals("context-window", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("context-compaction-headroom", StringComparison.OrdinalIgnoreCase)
                    ? GaugeKind.Tokens
                    : GaugeKind.Value;
            var matchers = new List<GaugeMatcher>();
            foreach (var rule in rules)
            {
                if (!TryMatcher(name, kind, rule, out var matcher, out error))
                {
                    return false;
                }

                matchers.Add(matcher!);
            }

            read[name] = matchers;
        }

        next = read;
        return true;
    }

    private enum GaugeKind
    {
        Percent,
        Tokens,
        Value
    }

    private static bool TryMatcher(
        string gauge,
        GaugeKind kind,
        GaugeRule rule,
        out GaugeMatcher? matcher,
        out string error)
    {
        matcher = null;
        error = string.Empty;
        var label = "Invalid theme gauge  " + gauge;
        if (!IsStyle(rule.Style))
        {
            error = label + " color " + rule.Style;
            return false;
        }

        var hasRange = rule.From is not null || rule.To is not null;
        var hasValue = rule.Match.Count > 0 || rule.Pattern is not null;
        if (kind == GaugeKind.Percent || (kind == GaugeKind.Tokens && !hasValue))
        {
            var from = rule.From ?? 0;
            var to = rule.To ?? (kind == GaugeKind.Percent ? 100 : double.PositiveInfinity);
            var upper = kind == GaugeKind.Percent ? 100 : double.PositiveInfinity;
            if (hasValue || double.IsNaN(from) || double.IsNaN(to) || !(from >= 0 && to <= upper && from <= to))
            {
                error = kind == GaugeKind.Percent
                    ? label + " rules need 0 <= from <= to <= 100"
                    : label + " rules need 0 <= from <= to, in tokens";
                return false;
            }

            matcher = new GaugeMatcher(rule, null);
            return true;
        }

        if (hasRange || hasValue == false || (rule.Match.Count > 0 && rule.Pattern is not null))
        {
            error = label + " rules need match or regex";
            return false;
        }

        Regex? pattern = null;
        if (rule.Pattern is not null)
        {
            try
            {
                pattern = new Regex(rule.Pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, PatternTimeout);
            }
            catch (ArgumentException)
            {
                error = label + " regex " + rule.Pattern + " is not valid";
                return false;
            }
        }

        matcher = new GaugeMatcher(rule, pattern);
        return true;
    }

    internal static string Get(string name) => _current[name];

    internal static string PaintColor(string color) => PaintColor(color, TransparencyMarker);

    private static string PaintColor(string color, Color? transparency) =>
        transparency is { } marker && color.Equals("default", StringComparison.OrdinalIgnoreCase)
            ? marker.ToMarkup()
            : color;

    internal static string PaintStyle(string name) =>
        ThemeBackgrounds.IsLocal(name) ? PaintColor(Get(name)) : Get(name);

    internal static string GetBuiltIn(string name) => DefaultPalette[name];

    private static bool HasBackground(string value) =>
        Style.TryParse(value.Trim(), out var style)
        && (style.Background != Color.Default || style.Decoration.HasFlag(Decoration.Invert));

    private static bool IsStyle(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.IndexOfAny(['[', ']']) < 0
        && Style.TryParse(value.Trim(), out _);
}
