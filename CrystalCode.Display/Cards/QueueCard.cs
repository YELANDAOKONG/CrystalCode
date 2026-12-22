using System.Text;

using Spectre.Console;
using Spectre.Console.Rendering;

using CrystalCode.Display.Composer;
using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Cards;

/// <summary>
/// Sticky follow-up list painted above the composer until the items are sent.
/// </summary>
public static class QueueCard
{
    public const int MaximumVisible = 4;
    private const int CardColumns = 10;

    public static IReadOnlyList<PaintLine> Compact(IReadOnlyList<ComposerDraft> items, int width, int rows)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (rows <= 0 || width <= 0 || items.Count == 0)
        {
            return [];
        }

        var visible = Math.Min(items.Count, Math.Min(MaximumVisible, rows));
        var lines = new List<PaintLine>(visible);
        for (var i = 0; i < visible; i++)
        {
            var item = items[i];
            var groups = item.Attachments.GroupBy(attachment => attachment.Kind).ToArray();
            var labels = groups.Select(group => ($"{group.Key} ×{group.Count()}", group.First().Color)).ToArray();
            var prefix = $"  {i + 1}.  ";
            var heading = $"Queued ({items.Count})  ";
            var summaryWidth = labels.Sum(label => TextWidth.Measure(label.Item1)) + Math.Max(0, labels.Length - 1);
            if (i == 0 && TextWidth.Measure(prefix) + heading.Length + summaryWidth <= width)
            {
                prefix = "  " + heading + $"{i + 1}.  ";
            }

            prefix = TextWidth.Truncate(prefix, width);
            var available = Math.Max(0, width - TextWidth.Measure(prefix));
            var summary = AttachmentLine(labels, available);
            var bodyWidth = available - TextWidth.Measure(summary.Plain) - (summary.Plain.Length > 0 ? 2 : 0);
            var body = TextWidth.Truncate(TerminalText.SanitizeLine(item.Text).Trim(), bodyWidth);
            var gap = body.Length > 0 && summary.Plain.Length > 0 ? "  " : string.Empty;
            lines.Add(new PaintLine(
                Styled(prefix, Theme.Warning) + Styled(body, Theme.User) + gap + summary.Markup,
                prefix + body + gap + summary.Plain));
        }

        return lines;
    }

    public static IRenderable? TryCreate(IReadOnlyList<ComposerDraft> items, int width)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return null;
        }

        var available = Math.Max(1, width - CardColumns);
        var grid = new Grid();
        grid.AddColumn(new GridColumn().PadRight(2));
        grid.AddColumn();
        var visible = Math.Min(items.Count, MaximumVisible);
        for (var i = 0; i < visible; i++)
        {
            var item = items[i];
            var body = TextWidth.Truncate(TerminalText.SanitizeLine(item.Text).Trim(), available);
            var attachments = AttachmentLine(item.Attachments.Select(attachment =>
                (attachment.Label, attachment.Color)).ToArray(), available);
            var number = new Markup(Styled($"{i + 1}.", Theme.Warning));
            if (body.Length > 0 || item.Attachments.IsEmpty)
            {
                grid.AddRow(number, new Markup(Styled(body, Theme.User)));
                number = new Markup(string.Empty);
            }

            if (!item.Attachments.IsEmpty)
            {
                grid.AddRow(number, new Markup(attachments.Markup));
            }
        }

        if (items.Count > MaximumVisible)
        {
            grid.AddRow(new Markup(Styled("+", Theme.Muted)),
                new Markup(Styled(TextWidth.Truncate($"{items.Count - MaximumVisible} more queued", available), Theme.Muted)));
        }

        var panel = new Panel(grid)
        {
            Header = new PanelHeader(items.Count == 1 ? "Queued Follow-up" : $"Queued ({items.Count})"),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse(Theme.Rule),
            Padding = new Padding(1, 0, 1, 0),
            Expand = true
        };
        return new Padder(panel, new Padding(2, 0, 0, 0));
    }

    private static PaintLine AttachmentLine((string Text, string Color)[] labels, int width)
    {
        var plain = new StringBuilder();
        var markup = new StringBuilder();
        for (var i = 0; i < labels.Length; i++)
        {
            var gap = plain.Length > 0 ? " " : string.Empty;
            var remaining = labels.Length - i - 1;
            var reserve = remaining > 0 ? $" +{remaining}".Length : 0;
            if (TextWidth.Measure(plain.ToString()) + gap.Length + TextWidth.Measure(labels[i].Text) + reserve > width)
            {
                var overflow = TextWidth.Truncate($"+{labels.Length - i}", width - TextWidth.Measure(plain.ToString()) - gap.Length);
                plain.Append(gap).Append(overflow);
                markup.Append(gap).Append(Styled(overflow, Theme.Muted));
                break;
            }

            plain.Append(gap).Append(labels[i].Text);
            markup.Append(gap).Append(Styled(labels[i].Text, labels[i].Color));
        }

        return new PaintLine(markup.ToString(), plain.ToString());
    }

    private static string Styled(string text, string color) => $"[{color}]{MarkupText.Escape(text)}[/]";
}
