using CrystalCode.Display.Paint;
using Spectre.Console;

namespace CrystalCode.Display.Transcript;

internal static class LayoutMenu
{
    internal const int Count = 9;

    internal static IReadOnlyList<PaintLine> Paint(TranscriptLayout layout, int selected, int width, int height, string? error)
    {
        string Mode(string mode) => mode switch
        {
            "done" => "Fold after reply",
            "earlier" => "Keep latest open",
            _ => "Off"
        };
        string On(bool enabled) => enabled ? "On" : "Off";
        var grouping = layout.ToolGrouping switch
        {
            "each" => "Separate cards",
            "group" => "Group · single card",
            "line" => "Group · single line",
            _ => "Always group"
        };
        (string Label, string Value)[] items =
        [
            ("Tool display", grouping),
            ("Thinking", Mode(layout.Thinking)),
            ("Tool calls", Mode(layout.Tools)),
            ("Process", Mode(layout.Process)),
            ("Reopen previous", On(layout.ReopenPrevious)),
            ("User preview", layout.Preview == 0 ? "Full" : $"{layout.Preview} lines"),
            ("Fade in", On(layout.FadeIn)),
            ("Message spacing", layout.MessageSpacing == 1 ? "1 blank line" : $"{layout.MessageSpacing} blank lines"),
            ("Sidebar · F10", !layout.TodoSidebar ? "Off" : layout.SidebarSession ? "Session" : "Todos")
        ];
        var lines = new List<string>();
        var available = Math.Max(1, width - 4);
        foreach (var (label, value) in items)
        {
            var active = lines.Count == selected;
            var gap = new string(' ', Math.Max(1, available - 2 - TextWidth.Measure(label + value)));
            var text = TextWidth.Truncate((active ? "› " : "  ") + label + gap + value, available);
            lines.Add($"[{(active ? Theme.Selected : Theme.User)}]{MarkupText.Escape(text)}[/]");
        }
        lines.Add("");
        lines.Add(MarkupText.Escape(TextWidth.Truncate(error ?? "Arrows: change   Click: cycle   Esc: close", available)));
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
