using CrystalCode.Display.Paint;
using Spectre.Console;

namespace CrystalCode.Display.Transcript;

internal sealed class SettingsPage(string heading, string controls, int count, params (int Start, string Title)[] groups)
{
    internal int Count => count;
    internal int PinnedRows { get; init; }
    internal bool NumberItems { get; init; }
    internal bool ShowActiveGroup { get; init; }

    private bool ShowHeadings(int height) => height == 0 || height >= count + groups.Length + 5;

    private int Stride(int height) => Math.Clamp((height - 5 - groups.Length * 2) / count, 1, 3);

    private int _firstVisible;

    private int ItemRow(int index, int height)
    {
        if (index >= count - PinnedRows && height > 0)
        {
            return height - 5 - (count - 1 - index);
        }
        if (height > 0 && count > height - 5)
        {
            var visible = height - 5 - PinnedRows;
            var offset = index - _firstVisible;
            return offset >= 0 && offset < visible ? 1 + offset : -1;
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
        var visible = height - 5 - PinnedRows;
        if (count > height - 5)
        {
            var target = Math.Min(selected, count - PinnedRows - 1);
            _firstVisible = Math.Clamp(_firstVisible, Math.Max(0, target - visible + 1), Math.Min(target, count - PinnedRows - visible));
        }
        var available = Math.Max(1, width - 4);
        var lines = new string[height - 2];
        Array.Fill(lines, "");
        var detailed = Stride(height) > 1;
        var labelWidth = Math.Max(NumberItems ? 28 : 24, items.Max(item => item.Label.Length) + (NumberItems ? 6 : 1));
        var inline = !detailed && available >= Math.Max(110, labelWidth + 26 + items.Max(item => item.Hint.Length));
        for (var index = 0; index < items.Count; index++)
        {
            var (label, value, hint) = items[index];
            var row = ItemRow(index, height) - 1;
            if (row < 0)
            {
                continue;
            }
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
        lines[^3] = !inline && (!detailed || selected >= count - PinnedRows)
            ? $"[{Theme.Muted}]  {items[selected].Hint}[/]"
            : $"[{Theme.Rule}]{new string('─', available)}[/]";
        lines[^2] = error is null
            ? $"[{Theme.Muted}]Changes are saved automatically.[/]"
            : $"[{Theme.Fail}]{MarkupText.Escape(TextWidth.Truncate(error, available))}[/]";
        lines[^1] = controls;
        var group = ShowActiveGroup && selected < count - PinnedRows
            ? groups.LastOrDefault(group => group.Start <= selected).Title : null;
        var titleText = group is null ? heading : $"{heading}: {group}";
        var panel = new Panel(new Markup(string.Join("\n", lines)))
        {
            Header = new PanelHeader(count > height - 5
                ? $" {titleText}  {_firstVisible + 1}-{_firstVisible + visible} of {count - PinnedRows} "
                : $" {titleText} "),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse(Theme.Accent),
            Expand = true
        };
        return WidgetPaint.CardLines(panel, width).Take(height).ToArray();
    }
}
