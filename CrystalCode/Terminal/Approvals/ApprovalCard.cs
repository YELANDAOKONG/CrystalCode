using Spectre.Console;
using Spectre.Console.Rendering;

using Crystal.Tools;
using CrystalCode.Display.Paint;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Terminal.Approvals;

/// <summary>
/// Permission card: Title Case fields inside a Spectre panel.
/// </summary>
public static class ApprovalCard
{
    private const string DenyHint = "N Deny  ·  R Deny + reason";

    public const string KeysHint = "Y Once  ·  S Session  ·  A Always  ·  " + DenyHint;

    private const string ExtendedLabel = "Extended review";

    public static string ActionLine(ToolCall call) =>
        ToolCallText.Summary(call.Name, call.Arguments);

    public static string Field(string label, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(value);
        return label + "  " + DisplayCase.Token(value);
    }

    public static IReadOnlyList<string> PassLines(
        ToolCall call,
        ToolClassification classification,
        ApprovalPassReason reason,
        ApprovalReviewVerdict? review = null,
        ApprovalReviewVerdict? extendedReview = null)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(classification);
        ArgumentNullException.ThrowIfNull(reason);
        var lines = new List<string>
        {
            ActionLine(call),
            Field("Status", "allowed"),
            Field("Reason", reason.Value),
            Field("Risk", classification.Risk.Value),
            Field("Authority", classification.Authority.Value)
        };
        if (!string.IsNullOrWhiteSpace(classification.Summary))
        {
            lines.Add(classification.Summary);
        }

        AddVerdictLines(lines, review, label: null);
        AddVerdictLines(lines, extendedReview, ExtendedLabel);

        return lines;
    }

    public static IRenderable PassWidget(
        ToolCall call,
        ToolClassification classification,
        ApprovalPassReason reason,
        ApprovalReviewVerdict? review = null,
        ApprovalReviewVerdict? extendedReview = null)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(classification);
        ArgumentNullException.ThrowIfNull(reason);
        return Card(
            ActionLine(call),
            HostRows(classification, reason),
            classification.Summary,
            review,
            extendedReview,
            ApprovalDiff.Lines(call),
            footer: null,
            expand: false);
    }

    public static IRenderable AskWidget(
        ToolCall call,
        ToolClassification classification,
        ApprovalReviewVerdict? review = null,
        ApprovalReviewVerdict? extendedReview = null)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(classification);
        return Card(
            ActionLine(call),
            AskRows(classification),
            classification.Summary,
            review,
            extendedReview,
            ApprovalDiff.Lines(call),
            classification.AllowsReusableGrant ? KeysHint : "Y Once  ·  " + DenyHint,
            expand: true);
    }

    internal static IRenderable DenialReasonWidget(ToolCall call, string text, int cursor)
    {
        var before = MarkupText.Escape(TerminalText.Reveal(text[..cursor]));
        var after = MarkupText.Escape(TerminalText.Reveal(text[cursor..]));
        var panel = new Panel(new Rows(
            Prose(ActionLine(call), Theme.Chrome),
            new Markup($"[{Theme.Muted}]Optional. Shared with the model. Do not include secrets.[/]"),
            new Markup($"[{Theme.User} bold]> [/]{before}[{Theme.Accent} bold]|[/]{after}"),
            new Markup($"[{Theme.Muted}]Enter Deny  ·  Esc Back[/]")))
        {
            Header = new PanelHeader("Denial reason"),
            Border = BoxBorder.Rounded,
            Padding = new Padding(1, 0, 1, 0),
            Expand = true
        };
        return new ApprovalWidget(panel);
    }

    public static IReadOnlyList<string> SplitRationale(string? rationale)
    {
        if (string.IsNullOrWhiteSpace(rationale))
        {
            return [];
        }

        var lines = new List<string>();
        foreach (var line in rationale.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                lines.Add(trimmed);
            }
        }

        return lines;
    }

    public static string CompactArguments(string arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var flat = TerminalText.Reveal(arguments
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim());
        if (flat is "{}" or "")
        {
            return string.Empty;
        }

        return flat.Length <= 80 ? flat : flat[..77] + "...";
    }

    private static IRenderable Card(
        string header,
        IReadOnlyList<(string Label, string Value, string Color)> fields,
        string? summary,
        ApprovalReviewVerdict? review,
        ApprovalReviewVerdict? extendedReview,
        IReadOnlyList<(string Color, string Text)> preview,
        string? footer,
        bool expand)
    {
        var blocks = new List<IRenderable> { FieldGrid(fields) };
        if (!string.IsNullOrWhiteSpace(summary))
        {
            blocks.Add(Prose(summary, Theme.Chrome));
        }

        AddVerdictBlocks(blocks, review, label: null);
        AddVerdictBlocks(blocks, extendedReview, ExtendedLabel);

        AddPreview(blocks, preview);

        if (!string.IsNullOrWhiteSpace(footer))
        {
            blocks.Add(new Markup($"[{Theme.Warning} bold]{MarkupText.Escape(footer)}[/]"));
        }

        var panel = new Panel(new Rows(blocks))
        {
            Header = new PanelHeader(MarkupText.Escape(TerminalText.Reveal(header))),
            Border = BoxBorder.Rounded,
            Padding = new Padding(1, 0, 1, 0),
            Expand = expand
        };
        return new ApprovalWidget(panel);
    }

    private static void AddVerdictLines(
        List<string> lines,
        ApprovalReviewVerdict? review,
        string? label)
    {
        if (review is null)
        {
            return;
        }

        if (label is not null)
        {
            lines.Add(label);
        }

        lines.Add(Field("Outcome", review.Outcome));
        lines.Add(Field("Risk", review.RiskLevel.Value));
        lines.Add(Field("Authority", review.UserAuthorization.Value));
        foreach (var line in SplitRationale(review.Rationale))
        {
            lines.Add(line);
        }
    }

    private static void AddVerdictBlocks(
        List<IRenderable> blocks,
        ApprovalReviewVerdict? review,
        string? label)
    {
        if (review is null)
        {
            return;
        }

        blocks.Add(label is null
            ? new Rule { Style = Style.Parse(Theme.Rule) }
            : new Rule(MarkupText.Escape(label)) { Style = Style.Parse(Theme.Rule) });
        blocks.Add(
            FieldGrid(
            [
                ("Outcome", DisplayCase.Token(review.Outcome), Theme.Ok),
                ("Risk", DisplayCase.Token(review.RiskLevel.Value), Theme.Review),
                ("Authority", DisplayCase.Token(review.UserAuthorization.Value), Theme.Review)
            ]));
        foreach (var line in SplitRationale(review.Rationale))
        {
            blocks.Add(Prose(line, Theme.Review));
        }
    }

    private static List<(string Label, string Value, string Color)> HostRows(
        ToolClassification classification,
        ApprovalPassReason reason) =>
    [
        ("Status", DisplayCase.Token("allowed"), Theme.Ok),
        ("Reason", DisplayCase.Token(reason.Value), Theme.Review),
        ("Risk", DisplayCase.Token(classification.Risk.Value), Theme.Review),
        ("Authority", DisplayCase.Token(classification.Authority.Value), Theme.Review)
    ];

    private static List<(string Label, string Value, string Color)> AskRows(
        ToolClassification classification) =>
    [
        ("Risk", DisplayCase.Token(classification.Risk.Value), Theme.Review),
        ("Authority", DisplayCase.Token(classification.Authority.Value), Theme.Review)
    ];

    private static Grid FieldGrid(IReadOnlyList<(string Label, string Value, string Color)> fields)
    {
        var grid = new Grid();
        grid.AddColumn(new GridColumn().PadRight(2));
        grid.AddColumn();
        foreach (var field in fields)
        {
            grid.AddRow(
                new Markup($"[{Theme.Chrome}]{MarkupText.Escape(field.Label)}[/]"),
                new Markup($"[{field.Color}]{MarkupText.Escape(field.Value)}[/]"));
        }

        return grid;
    }

    // Removed and added lines are drawn on a tinted background. Within a run of
    // removed lines followed by a run of added lines, the pair at the same
    // position also marks the words that changed.
    private static void AddPreview(List<IRenderable> blocks, IReadOnlyList<(string Color, string Text)> preview)
    {
        var index = 0;
        while (index < preview.Count)
        {
            var line = preview[index];
            if (line.Color != Theme.DiffRemoved && line.Color != Theme.DiffAdded)
            {
                blocks.Add(Prose(line.Text, line.Color));
                index++;
                continue;
            }

            var removed = new List<string>();
            while (index < preview.Count && preview[index].Color == Theme.DiffRemoved)
            {
                removed.Add(preview[index++].Text[1..]);
            }

            var added = new List<string>();
            while (index < preview.Count && preview[index].Color == Theme.DiffAdded)
            {
                added.Add(preview[index++].Text[1..]);
            }

            foreach (var diff in DiffLines.Hunk(removed, added))
            {
                blocks.Add(new Markup(diff.Markup));
            }
        }
    }

    private static Markup Prose(string text, string color) =>
        new($"[{color}]{MarkupText.Escape(TerminalText.Reveal(text))}[/]");
}
