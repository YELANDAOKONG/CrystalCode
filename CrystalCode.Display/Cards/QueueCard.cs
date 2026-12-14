using CrystalCode.Display.Paint;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace CrystalCode.Display.Cards;

/// <summary>
/// Sticky follow-up list painted above the composer until the items are sent.
/// </summary>
public static class QueueCard
{
    public const int MaximumVisible = 4;

    public static IReadOnlyList<PaintLine> Compact(IReadOnlyList<string> items, int width, int rows)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (rows <= 0 || items.Count == 0)
        {
            return [];
        }

        var visible = Math.Min(items.Count, Math.Min(MaximumVisible, rows));
        var lines = new List<PaintLine>(visible);
        for (var i = 0; i < visible; i++)
        {
            var prefix = i == 0 ? $"  Queued ({items.Count})  " : "  ";
            var text = TerminalText.SanitizeLine(items[i]);
            lines.Add(PaintLine.Colored(Theme.User, TextWidth.Truncate($"{prefix}{i + 1}.  {text}", width)));
        }

        return lines;
    }

    public static IRenderable? TryCreate(IReadOnlyList<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
        {
            return null;
        }

        var grid = new Grid();
        grid.AddColumn(new GridColumn().PadRight(2));
        grid.AddColumn();
        var visible = Math.Min(items.Count, MaximumVisible);
        for (var i = 0; i < visible; i++)
        {
            grid.AddRow(
                new Markup($"[{Theme.Warning}]{i + 1}.[/]"),
                new Markup($"[{Theme.User}]{MarkupText.Escape(items[i])}[/]"));
        }

        if (items.Count > MaximumVisible)
        {
            var more = items.Count - MaximumVisible;
            grid.AddRow(
                new Markup($"[{Theme.Muted}]+[/]"),
                new Markup($"[{Theme.Muted}]{more} more queued[/]"));
        }

        var headerTitle = items.Count == 1 ? "Queued Follow-up" : $"Queued ({items.Count})";
        var panel = new Panel(grid)
        {
            Header = new PanelHeader(headerTitle),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse(Theme.Rule),
            Padding = new Padding(1, 0, 1, 0),
            Expand = true
        };
        return new Padder(panel, new Padding(2, 0, 0, 0));
    }
}
