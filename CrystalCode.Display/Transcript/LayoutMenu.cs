using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Transcript;

internal static class LayoutMenu
{
    internal const int SessionRow = 13;
    internal const int StatusLineRow = SessionRow + 1;
    internal const int ResumeRow = StatusLineRow + 1;
    internal const int BashPreviewRow = ResumeRow + 1;
    internal const int BashLinesRow = BashPreviewRow + 1;

    internal static readonly SettingsPage Page = new("Transcript layout",
        "Up/Down select    Left/Right change    Click cycle    Esc close", BashLinesRow + 1,
        (0, "Tools and folding"), (5, "Messages"), (11, "Sidebar and status line"), (ResumeRow, "Session picker"), (BashPreviewRow, "Live Bash"));

    internal static IReadOnlyList<PaintLine> Paint(TranscriptLayout layout, int selected, int width, int height, string? error, bool customStatusLine = false)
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
            ("Report folding", On(layout.ReportFolding), "Allow F5 and heading clicks to fold command reports."),
            ("Report initial state", layout.CollapseReports ? "Collapsed" : "Expanded", "Choose how reports start when report folding is on."),
            ("Child notes", layout.ChildNotes switch
            {
                "expanded" => "Expanded",
                "hidden" => "Hidden",
                _ => "Collapsed"
            }, "Choose how child session notes start or hide them entirely."),
            ("Message spacing", Spacing(layout.MessageSpacing), "Add blank lines between visible transcript blocks."),
            ("Sidebar · F10", !layout.TodoSidebar ? "Off" : layout.SidebarDetail ?? (layout.SidebarSession ? "Session" : "Todos"), "Show the right sidebar and choose its active tab."),
            ("Todo spacing", Spacing(layout.TodoSpacing), "Add blank lines between sidebar tasks when space permits."),
            ("Session sidebar", (layout.SessionSidebar?.Preset ?? SessionSidebarOptions.Default.Preset) + "  ›", "Enter or click to edit layout, fields, spacing and folding."),
            ("Status line", customStatusLine ? "Custom  ›" : "Adaptive  ›", "Edit status line fields, order and title case or reset the line."),
            ("Resume density", layout.ResumeDensity switch
            {
                "compact" => "Compact",
                "spacious" => "Spacious",
                _ => "Comfortable"
            }, "Change the spacing and workspace layout in /resume."),
            ("Preview Mode", layout.BashPreview switch
            {
                "off" => "Off",
                "expanded" => "Expanded",
                _ => "Compact"
            }, "Choose how foreground Bash output appears. F2 expands, cycles or folds it."),
            ("Output Lines", $"{layout.BashPreviewLines}", "Maximum lines in an expanded Bash preview.")
        ];
        return Page.Paint(items, selected, width, height, error);
    }
}
