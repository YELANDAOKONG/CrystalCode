using System.Text;

using CrystalCode.Display.Cards;
using CrystalCode.Display.Input;
using CrystalCode.Display.Input.Interfaces;
using CrystalCode.Display.Paint;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Shell;

namespace CrystalCode.Terminal;

internal sealed class BashTaskPage(
    Func<IReadOnlyList<BackgroundTaskSnapshot>> list,
    Func<string, int, int, BackgroundTaskLog?> read)
{
    private const int AnimationMilliseconds = 250;
    private const int TailCharacters = 16_384;
    private const int WideColumns = 100;
    private const int MaximumListColumns = 34;
    private const int MaximumStackedTasks = 4;

    private IReadOnlyList<BackgroundTaskSnapshot> _tasks = [];
    private int _index;
    private bool _followEnabled = true;
    private bool _atEnd = true;
    // Negative offsets reveal wrapped command details above the first output row.
    private int _top;
    private string _details = "";
    private List<string> _detailLines = [];
    private bool _expired;
    private int _rows = 1;
    private int _width;
    private string? _confirmationTaskId;
    private string? _loadedTaskId;
    private int _loadedEndOffset = -1;
    private bool _fullLog;
    private string _text = "";
    private List<string> _lines = [];
    private long _nextAnimation;

    private BackgroundTaskSnapshot? Selected => _tasks.Count == 0 ? null : _tasks[_index];
    internal bool Closed { get; private set; }
    internal bool? SidebarOverride { get; set; }
    private bool ShowSidebar => SidebarOverride ?? _tasks.Count > 1;
    private bool Active => Selected?.Status is BackgroundTaskStatus.Starting or BackgroundTaskStatus.Running;
    internal bool Following => Active && _followEnabled;
    internal string? Notice { get; set; }
    internal string? Copy { get; set; }
    internal string? StopId { get; set; }

    internal static bool IsShortcut(IInputEvent item) =>
        item is InputKey { Key: ConsoleKey.B, Modifiers: ConsoleModifiers.Control };

    internal bool AnimationDue()
    {
        if (!Active || Environment.TickCount64 < _nextAnimation)
        {
            return false;
        }
        _nextAnimation = Environment.TickCount64 + AnimationMilliseconds;
        return true;
    }

    internal bool Refresh()
    {
        var id = Selected?.TaskId;
        _tasks = list();
        _index = 0;
        for (var i = 0; i < _tasks.Count; i++)
        {
            if (_tasks[i].TaskId == id)
            {
                _index = i;
                break;
            }
        }
        if (Selected?.TaskId != id)
        {
            _atEnd = true;
            Notice = null;
        }
        if (!Active || Selected?.TaskId != id)
        {
            _confirmationTaskId = null;
        }
        return true;
    }

    internal void Handle(IInputEvent item)
    {
        var key = item is InputKey { Modifiers: ConsoleModifiers.None } input ? input.Key : default;
        if (_confirmationTaskId is { } id)
        {
            if (key == ConsoleKey.Y && Selected?.TaskId == id)
            {
                StopId = id;
            }
            if (item is InputKey)
            {
                _confirmationTaskId = null;
            }
            return;
        }
        if (key == ConsoleKey.Escape || IsShortcut(item))
        {
            Closed = true;
            return;
        }
        if (key is ConsoleKey.F10 or ConsoleKey.B)
        {
            SidebarOverride = !ShowSidebar;
            Notice = null;
            return;
        }
        if (Selected is not { } task)
        {
            return;
        }
        if (item is InputKey or InputWheel)
        {
            Notice = null;
        }
        switch (key)
        {
            case ConsoleKey.UpArrow:
            case ConsoleKey.DownArrow:
                var next = Math.Clamp(_index + (key == ConsoleKey.UpArrow ? -1 : 1), 0, _tasks.Count - 1);
                if (next != _index)
                {
                    _index = next;
                    _atEnd = true;
                }
                break;
            case ConsoleKey.S when Active:
                _confirmationTaskId = task.TaskId;
                break;
            case ConsoleKey.C:
                Copy = ReadText(task, full: true);
                if (string.IsNullOrEmpty(Copy))
                {
                    Notice = Copy is null ? "Log changed. Try again." : "No output to copy.";
                    Copy = null;
                }
                break;
            case ConsoleKey.L:
            case ConsoleKey.End:
                Load(task, full: !Following);
                _atEnd = true;
                break;
            case ConsoleKey.T:
            case ConsoleKey.Home:
                Browse(task);
                _top = -_detailLines.Count;
                break;
            case ConsoleKey.PageUp:
                Scroll(task, -_rows);
                break;
            case ConsoleKey.PageDown:
                Scroll(task, _rows);
                break;
            case ConsoleKey.Spacebar when Active:
                _followEnabled = !_followEnabled;
                if (_followEnabled)
                {
                    _atEnd = true;
                }
                else
                {
                    Browse(task);
                }
                break;
            default:
                if (item is InputWheel wheel)
                {
                    Scroll(task, -wheel.Delta);
                }
                break;
        }
    }

    private void Browse(BackgroundTaskSnapshot task)
    {
        if (!_atEnd)
        {
            return;
        }
        if (!_fullLog || _loadedTaskId != task.TaskId)
        {
            Load(task, full: true);
        }
        _top = Math.Max(0, _lines.Count - _rows);
        _atEnd = false;
    }

    private void Scroll(BackgroundTaskSnapshot task, int delta)
    {
        if (delta == 0 || _atEnd && delta > 0)
        {
            return;
        }
        Browse(task);
        if (_top < 0 && delta > 0)
        {
            // Finish paging through long command details before advancing the output.
            _top = Math.Min(0, _top + delta);
            return;
        }
        _top = Math.Clamp(_top + delta, -_detailLines.Count, Math.Max(0, _lines.Count - _rows));
    }

    private string? ReadText(BackgroundTaskSnapshot task, bool full)
    {
        var offset = full ? task.LogStartOffset : Math.Max(task.LogStartOffset, task.LogEndOffset - TailCharacters);
        var buffer = new StringBuilder();
        while (offset < task.LogEndOffset)
        {
            var limit = Math.Min(WorkspaceLimits.MaximumBackgroundLogCharacters, task.LogEndOffset - offset);
            var chunk = read(task.TaskId, offset, limit);
            if (chunk is null || chunk.NextOffset <= offset)
            {
                return null;
            }
            buffer.Append(chunk.Text);
            offset = chunk.NextOffset;
        }
        return TerminalText.Sanitize(buffer.ToString());
    }

    private void Load(BackgroundTaskSnapshot task, bool full)
    {
        if (_loadedTaskId == task.TaskId && _loadedEndOffset == task.LogEndOffset && _fullLog == full)
        {
            return;
        }
        var text = ReadText(task, full);
        _loadedEndOffset = text is null ? -1 : task.LogEndOffset;
        _loadedTaskId = task.TaskId;
        _fullLog = full;
        _text = text ?? "Log changed. Refreshing...";
        _expired = full && task.LogStartOffset > 0;
        _details = full ? TerminalText.Sanitize("$ " + task.Command + "\n" + task.WorkingDirectory) : "";
        Wrap();
    }

    private void Wrap()
    {
        if (_width <= 0)
        {
            return;
        }
        _lines = TextWidth.Wrap(TextWidth.ExpandTabs(_text.TrimEnd('\n')), _width);
        _detailLines = _details.Length == 0 ? [] : TextWidth.Wrap(TextWidth.ExpandTabs(_details), _width);
    }

    private static string StatusLabel(BackgroundTaskStatus status) => status switch
    {
        BackgroundTaskStatus.Exited => "Completed",
        BackgroundTaskStatus.TimedOut => "Timed Out",
        _ => status.ToString()
    };

    private static string StatusColor(BackgroundTaskStatus status) => status switch
    {
        BackgroundTaskStatus.Exited => Theme.Ok,
        BackgroundTaskStatus.Failed => Theme.Fail,
        BackgroundTaskStatus.TimedOut => Theme.Warning,
        BackgroundTaskStatus.Stopped => Theme.Muted,
        _ => Theme.Accent
    };

    private int PaintControls(PaintLine[] frame, int width)
    {
        int Place(PaintLine primary, PaintLine secondary)
        {
            var plain = primary.Plain + " " + secondary.Plain;
            if (TextWidth.Measure(plain) <= width)
            {
                frame[^1] = new PaintLine(primary.Markup + " " + secondary.Markup, plain);
                return 1;
            }

            frame[^2] = primary.Fit(width);
            frame[^1] = secondary.Fit(width);
            return 2;
        }

        if (_confirmationTaskId is { } id)
        {
            return Place(
                PaintLine.Colored(Theme.Warning, $"  Stop {id} and its children?"),
                PaintLine.Colored(Theme.Chrome, "  Y Confirm   N Cancel"));
        }
        var select = _tasks.Count > 1 ? "↑/↓ Select   " : "";
        var end = Following ? "End Live" : "End Bottom";
        var sidebar = ShowSidebar ? "F10/B Hide List" : "F10/B Show List";
        var follow = Following ? "Space Pause Follow" : "Space Resume Follow";
        var actions = Active ? $"{follow}   S Stop   " : "";
        return Place(
            PaintLine.Colored(Theme.Chrome, "  " + (Notice ?? $"{actions}C Copy Log   Esc Close")),
            PaintLine.Colored(Theme.Muted, $"  {select}PgUp/PgDn Scroll   Home Top   {end}   {sidebar}"));
    }

    internal IReadOnlyList<PaintLine> Paint(int width, int height)
    {
        var frame = Enumerable.Repeat(PaintLine.Blank, height).ToArray();
        PaintLine Line(string style, string text, int size) =>
            PaintLine.Colored(style, TextWidth.Truncate(TerminalText.SanitizeLine(text), size));
        var taskCount = _tasks.Count == 1 ? "1 Task" : $"{_tasks.Count} Tasks";
        frame[0] = Line(Theme.Accent, $"  Background Bash    {taskCount}", width);
        if (Selected is not { } task)
        {
            frame[^1] = Line(Theme.Muted, "  Esc Close", width);
            frame[3] = Line(Theme.Muted, "  No background tasks in this session.", width);
            return frame;
        }

        var footerRows = PaintControls(frame, width);
        var showList = ShowSidebar;
        var wide = showList && width >= WideColumns;
        var left = wide ? Math.Min(MaximumListColumns, width / 3) : 0;
        var detail = width - left;
        var divider = wide ? PaintLine.Colored(Theme.Rule, "│") : PaintLine.Blank;
        var listWidth = wide ? left - 2 : width;
        var stride = wide ? 3 : 1;
        var count = 0;
        if (showList)
        {
            count = wide ? (height - footerRows - 2) / stride : Math.Min(MaximumStackedTasks, _tasks.Count);
        }
        var first = Math.Clamp(_index - count / 2, 0, Math.Max(0, _tasks.Count - count));
        for (var i = first; i < Math.Min(first + count, _tasks.Count); i++)
        {
            var entry = _tasks[i];
            var marker = i == _index ? "›" : " ";
            var taskRow = 2 + stride * (i - first);
            var status = StatusLabel(entry.Status);
            var label = wide ? entry.Command : $"{status,-9} {entry.Command}";
            frame[taskRow] = Line(i == _index ? Theme.Selected : Theme.Chrome,
                $" {marker} {label}", listWidth);
            if (wide)
            {
                frame[taskRow + 1] = Line(StatusColor(entry.Status), $"   {status}", listWidth);
            }
        }

        var start = wide || !showList ? 2 : 3 + count;
        void Write(int row, PaintLine line)
        {
            var before = frame[row];
            var gap = wide ? new string(' ', left - 1 - TextWidth.Measure(before.Plain)) : "";
            frame[row] = new(before.Markup + gap + divider.Markup + line.Markup,
                before.Plain + gap + divider.Plain + line.Plain);
        }

        var elapsed = (task.FinishedUtc ?? DateTimeOffset.UtcNow) - task.StartedUtc;
        elapsed = TimeSpan.FromSeconds(Math.Floor(elapsed.TotalSeconds));
        var exit = task.ExitCode is int code ? $"  Exit {code}" : "";
        var activity = Active
            ? "  " + BashOutputCard.Activity(Environment.TickCount64 / AnimationMilliseconds)
            : "";
        var summary = Line(StatusColor(task.Status), $"  {StatusLabel(task.Status)}{exit}  {elapsed:c}{activity}", detail);
        var available = detail - TextWidth.Measure(summary.Plain) - 2;
        var identity = Line(Theme.Muted, task.TaskId, available - 1);
        var padding = new string(' ', available - TextWidth.Measure(identity.Plain));
        Write(start, new PaintLine(summary.Markup + padding + identity.Markup, summary.Plain + padding + identity.Plain));

        const int summaryRows = 3;
        const int cardMargin = 2;
        var cardWidth = detail - cardMargin;
        _rows = height - start - summaryRows - footerRows - BashOutputCard.BorderRows;
        PrepareOutput(task, cardWidth - BashOutputCard.HorizontalInset);

        var row = start + 1;
        if (_top < 0)
        {
            var visibleDetails = Math.Min(-_top, height - row - footerRows - BashOutputCard.BorderRows - 1);
            for (var i = 0; i < visibleDetails; i++)
            {
                Write(row++, Line(Theme.Muted, "  " + _detailLines[_detailLines.Count + _top + i], detail));
            }
        }
        else
        {
            Write(row++, Line(Theme.Chrome, "  $ " + task.Command, detail));
            Write(row++, Line(Theme.Muted, "  " + task.WorkingDirectory, detail));
        }

        var visibleRows = height - row - footerRows - BashOutputCard.BorderRows;
        var title = task.Status switch
        {
            BackgroundTaskStatus.Starting or BackgroundTaskStatus.Running => Following ? "Output · Following" : "Output · Paused",
            _ => "Output"
        };
        foreach (var line in BashOutputCard.Paint(_lines, Math.Max(0, _top), visibleRows, cardWidth, title, _expired))
        {
            Write(row++, new PaintLine(" " + line.Markup, " " + line.Plain));
        }
        return frame;
    }

    private void PrepareOutput(BackgroundTaskSnapshot task, int columns)
    {
        if (_width != columns)
        {
            _width = columns;
            Wrap();
        }
        // Repainting or moving the viewport does not change the operator's follow preference.
        var changedTask = _loadedTaskId != task.TaskId;
        var newOutput = task.LogEndOffset != _loadedEndOffset;
        if (_followEnabled && newOutput)
        {
            _atEnd = true;
        }
        if (changedTask || _loadedEndOffset < 0 || !Active || Following && _atEnd)
        {
            Load(task, full: !Following);
        }
        if (_atEnd)
        {
            _top = Math.Max(0, _lines.Count - _rows);
        }
        _top = Math.Clamp(_top, -_detailLines.Count, Math.Max(0, _lines.Count - _rows));
    }
}
