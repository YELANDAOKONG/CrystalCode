namespace CrystalCode.Display.Transcript;

internal sealed record TranscriptLayout(
    string ToolGrouping = "single-group",
    string Thinking = "done",
    string Tools = "done",
    string Process = "done",
    bool ReopenPrevious = false,
    int Preview = 16,
    bool FadeIn = true,
    int MessageSpacing = 0,
    bool TodoSidebar = false,
    bool SidebarSession = false,
    int TodoSpacing = 1,
    string ResumeDensity = "comfortable",
    string? SidebarDetail = null,
    bool ReportFolding = false,
    bool CollapseReports = false,
    string ChildNotes = "collapsed",
    SessionSidebarOptions? SessionSidebar = null,
    string BashPreview = "compact",
    int BashPreviewLines = 6);
