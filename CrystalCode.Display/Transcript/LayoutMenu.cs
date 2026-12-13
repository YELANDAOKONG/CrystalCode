using CrystalCode.Display.Paint;
using Spectre.Console;

namespace CrystalCode.Display.Transcript;

internal static class LayoutMenu
{
    internal const int Count = 11;

    private static int Stride(int height) => height >= 44 ? 3 : height >= 34 ? 2 : 1;

    private static int ItemRow(int index, int height) =>
        3 + index * Stride(height) + (index >= 5 ? 2 : 0) + (index >= 8 ? 2 : 0) + (index >= 10 ? 2 : 0);

    internal static int HitTest(int row, int height)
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

    internal static IReadOnlyList<PaintLine> Paint(TranscriptLayout layout, int selected, int width, int height, string? error)
    {
        string Mode(string mode) => mode switch
        {
            "done" => "Fold after reply",
            "earlier" => "Keep latest open",
            _ => "Off"
        };
        string On(bool enabled) => enabled ? "On" : "Off";
        string Spacing(int lines) => lines == 1 ? "1 blank line" : $"{lines} blank lines";
        var grouping = layout.ToolGrouping switch
        {
            "each" => "Separate cards",
            "group" => "Group · single card",
            "line" => "Group · single line",
            _ => "Always group"
        };
        (string Label, string Value, string Hint)[] items =
        [
            ("Tool display", grouping, "Choose how consecutive tool calls are grouped."),
            ("Thinking", Mode(layout.Thinking), "Choose when to fold reasoning."),
            ("Tool calls", Mode(layout.Tools), "Choose when to fold tool details and results."),
            ("Process", Mode(layout.Process), "Group thinking and tools under a single process heading."),
            ("Reopen previous", On(layout.ReopenPrevious), "Allow a new reply to reopen the previous steps."),
            ("User preview", layout.Preview == 0 ? "Full" : $"{layout.Preview} lines", "Limit the preview of long user messages."),
            ("Fade in", On(layout.FadeIn), "Briefly fade in new messages."),
            ("Message spacing", Spacing(layout.MessageSpacing), "Add blank lines between visible transcript blocks."),
            ("Sidebar · F10", !layout.TodoSidebar ? "Off" : layout.SidebarSession ? "Session" : "Todos", "Show the right sidebar and choose its active tab."),
            ("Todo spacing", Spacing(layout.TodoSpacing), "Add blank lines between sidebar tasks when space permits."),
            ("Resume density", layout.ResumeDensity switch
            {
                "compact" => "Compact",
                "spacious" => "Spacious",
                _ => "Comfortable"
            }, "Change the spacing and workspace layout in /resume.")
        ];
        var available = Math.Max(1, width - 4);
        var lines = new string[height - 2];
        Array.Fill(lines, "");
        var detailed = Stride(height) > 1;
        var inline = !detailed && available >= 110;
        for (var index = 0; index < items.Length; index++)
        {
            var (label, value, hint) = items[index];
            var row = ItemRow(index, height) - 1;
            var title = index switch
            {
                0 => "Tools and folding",
                5 => "Messages",
                8 => "Sidebar",
                10 => "Session picker",
                _ => null
            };
            if (title is not null)
            {
                lines[row - 1] = $"[bold {Theme.Accent}]{title}[/]  [{Theme.Rule}]{new string('─', available - title.Length - 2)}[/]";
            }
            var active = index == selected;
            var marker = active ? "› " : "  ";
            var name = MarkupText.Escape(label.PadRight(24));
            var choice = MarkupText.Escape(value.PadRight(24));
            lines[row] = $"[{(active ? Theme.Selected : Theme.User)}]{marker}{name}[/][{(active ? Theme.Selected : Theme.Chrome)}]{choice}[/]";
            var description = $"[{Theme.Muted}]{MarkupText.Escape(hint)}[/]";
            if (detailed)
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
        lines[^1] = "Up/Down select    Left/Right change    Click cycle    Esc close";
        var panel = new Panel(new Markup(string.Join("\n", lines)))
        {
            Header = new PanelHeader(" Transcript layout "),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse(Theme.Accent),
            Expand = true
        };
        return WidgetPaint.Lines(panel, width).Take(height).ToArray();
    }
}
