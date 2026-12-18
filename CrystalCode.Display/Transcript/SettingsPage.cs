using CrystalCode.Display.Paint;
using Spectre.Console;

namespace CrystalCode.Display.Transcript;

internal sealed class SettingsPage(string heading, string controls, int count, params (int Start, string Title)[] groups)
{
    internal int Count => count;
    internal int PinnedRows { get; init; }
    internal bool NumberItems { get; init; }

    private bool ShowHeadings(int height) => height == 0 || height >= count + groups.Length + 5;

    private int Stride(int height) => Math.Clamp((height - 5 - groups.Length * 2) / count, 1, 3);

    private int ItemRow(int index, int height)
    {
        if (index >= count - PinnedRows && height > 0)
        {
            return height - 5 - (count - 1 - index);
        }
        // Drop blank rows before the last headings first to keep the footer clear.
        var headings = ShowHeadings(height) ? groups.Count(group => group.Start <= index) : 0;
        var spareRows = height == 0 ? groups.Length : Math.Max(0, height - 5 - count - groups.Length);
        return 1 + index * Stride(height) + headings + Math.Min(headings, spareRows);
    }

    internal int HitTest(int row, int height)
    {
        for (var index = 0; index < Count; index++)
        {
            if (ItemRow(index, height) == row)
            {
                return index;
            }
        }
        return -1;
    }

    internal IReadOnlyList<PaintLine> Paint(
        IReadOnlyList<(string Label, string Value, string Hint)> items, int selected, int width, int height, string? error)
    {
        var available = Math.Max(1, width - 4);
        var lines = new string[height - 2];
        Array.Fill(lines, "");
        var detailed = Stride(height) > 1;
        var inline = !detailed && available >= 110;
        for (var index = 0; index < items.Count; index++)
        {
            var (label, value, hint) = items[index];
            var row = ItemRow(index, height) - 1;
            var title = groups.FirstOrDefault(group => group.Start == index).Title;
            if (title is not null && ShowHeadings(height))
            {
                lines[row - 1] = $"[bold {Theme.Accent}]{title}[/]  [{Theme.Rule}]{new string('─', available - title.Length - 2)}[/]";
            }
            var active = index == selected;
            var marker = active ? "› " : "  ";
            var numbered = NumberItems && index < count - PinnedRows;
            var number = numbered ? $"({index + 1})" : "";
            var prefix = numbered ? $"[bold {Theme.Accent}]{number,4}[/] " : "";
            var labelWidth = NumberItems ? 28 : 24;
            var name = prefix + MarkupText.Escape(label.PadRight(labelWidth - (numbered ? 5 : 0)));
            var choice = MarkupText.Escape(value.PadRight(24));
            var color = value switch
            {
                "On" => Theme.Ok,
                "Off" => Theme.Muted,
                _ => active ? Theme.Semantic("focused", Theme.Selected) : Theme.Chrome
            };
            lines[row] = $"[{(active ? Theme.Semantic("focused", Theme.Selected) : Theme.User)}]{marker}{name}[/][{color}]{choice}[/]";
            var description = $"[{Theme.Muted}]{MarkupText.Escape(hint)}[/]";
            if (detailed && index < count - PinnedRows)
            {
                lines[row + 1] = "  " + description;
            }
            else if (inline)
            {
                lines[row] += description;
            }
        }
        lines[^3] = !detailed && !inline
            ? $"[{Theme.Muted}]  {items[selected].Hint}[/]"
            : $"[{Theme.Rule}]{new string('─', available)}[/]";
        lines[^2] = error is null
            ? $"[{Theme.Muted}]Changes are saved automatically.[/]"
            : $"[{Theme.Fail}]{MarkupText.Escape(TextWidth.Truncate(error, available))}[/]";
        lines[^1] = controls;
        var panel = new Panel(new Markup(string.Join("\n", lines)))
        {
            Header = new PanelHeader($" {heading} "),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse(Theme.Accent),
            Expand = true
        };
        return WidgetPaint.CardLines(panel, width).Take(height).ToArray();
    }
}
