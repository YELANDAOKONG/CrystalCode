using System.Text.Json;

using CrystalCode.Display.Cards;
using CrystalCode.Display.Transcript;

namespace CrystalCode.Terminal;

internal sealed class TranscriptPreferences(string root)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly string[] _modes = ["done", "earlier", "off"];
    private static readonly string[] _groups = ["single-group", "each", "group", "line"];
    private static readonly int[] _limits = [4, 8, 12, 16, 24, 32, 64, 0];
    private static readonly string[] _densities = ["compact", "comfortable", "spacious"];
    private static readonly int[] _spacing = [0, 1, 2];
    private static readonly string[] _bashModes = ["off", "compact", "expanded"];
    private static readonly int[] _bashLines = [3, 6, 10, 16];
    private static readonly int[] _bashIntervals = [100, 200, 500, 1000];
    private readonly string _path = Path.Combine(root, "transcript.json");
    internal string? Error { get; private set; }

    internal TranscriptLayout Load()
    {
        try
        {
            if (File.Exists(_path) && JsonSerializer.Deserialize<TranscriptLayout>(File.ReadAllText(_path), _json) is { } value)
            {
                if (_modes.Contains(value.Thinking) && _modes.Contains(value.Tools) && _modes.Contains(value.Process)
                    && _groups.Contains(value.ToolGrouping) && _limits.Contains(value.Preview)
                    && _spacing.Contains(value.MessageSpacing) && _spacing.Contains(value.TodoSpacing)
                    && value.SessionSidebar is null or { Spacing: >= 0 and <= 2, Preset: "Default" or "Full" or "Standard" or "Minimal" or "Custom" }
                    && _bashModes.Contains(value.BashPreview) && _bashLines.Contains(value.BashPreviewLines)
                    && _bashIntervals.Contains(value.BashRefreshMs) && _densities.Contains(value.ResumeDensity))
                {
                    return value;
                }
                Error = "Invalid layout. Using defaults.";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Error = "Cannot read layout. Using defaults.";
        }
        return new();
    }

    internal void Save(TranscriptLayout layout)
    {
        var temp = _path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(temp, JsonSerializer.Serialize(layout, _json));
            File.Move(temp, _path, true);
            Error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = "Cannot save layout. Changes apply to this session only.";
        }
    }

    internal static TranscriptLayout SelectSidebar(TranscriptLayout layout, string name) => layout with
    {
        TodoSidebar = true,
        SidebarSession = name != "Todos",
        SidebarDetail = name is "Agents" or "Pursue" ? name : null
    };

    internal static TranscriptLayout CycleSidebar(TranscriptLayout layout, SidebarTabs tabs, int direction, bool includeOff)
    {
        var names = tabs.Names;
        var index = Array.IndexOf(names, tabs.Active(layout.SidebarSession, layout.SidebarDetail));
        if (includeOff && !layout.TodoSidebar)
        {
            return SelectSidebar(layout, direction > 0 ? names[0] : names[^1]);
        }
        var next = index + direction;
        if (includeOff && (next < 0 || next >= names.Length))
        {
            return layout with { TodoSidebar = false };
        }
        return SelectSidebar(layout, names[(next + names.Length) % names.Length]);
    }

    internal static TranscriptLayout Change(TranscriptLayout layout, int row, int direction, SidebarTabs? tabs = null) => row switch
    {
        0 => layout with { ToolGrouping = Next(_groups, layout.ToolGrouping, direction) },
        1 => layout with { Thinking = Next(_modes, layout.Thinking, direction) },
        2 => layout with { Tools = Next(_modes, layout.Tools, direction) },
        3 => layout with { Process = Next(_modes, layout.Process, direction) },
        4 => layout with { ReopenPrevious = !layout.ReopenPrevious },
        5 => layout with { Preview = Next(_limits, layout.Preview, direction) },
        6 => layout with { FadeIn = !layout.FadeIn },
        7 => layout with { ReportFolding = !layout.ReportFolding },
        8 => layout with { CollapseReports = !layout.CollapseReports },
        9 => layout with { MessageSpacing = Next(_spacing, layout.MessageSpacing, direction) },
        10 => CycleSidebar(layout, tabs ?? new(false, false), direction, includeOff: true),
        11 => layout with { TodoSpacing = Next(_spacing, layout.TodoSpacing, direction) },
        LayoutMenu.ResumeRow => layout with { ResumeDensity = Next(_densities, layout.ResumeDensity, direction) },
        LayoutMenu.BashPreviewRow => layout with { BashPreview = Next(_bashModes, layout.BashPreview, direction) },
        LayoutMenu.BashLinesRow => layout with { BashPreviewLines = Next(_bashLines, layout.BashPreviewLines, direction) },
        LayoutMenu.BashRefreshRow => layout with { BashRefreshMs = Next(_bashIntervals, layout.BashRefreshMs, direction) },
        _ => layout
    };

    private static T Next<T>(T[] values, T value, int direction) =>
        values[(Array.IndexOf(values, value) + direction + values.Length) % values.Length];
}
