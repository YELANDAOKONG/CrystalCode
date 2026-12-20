using System.Text;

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
    private const int RefreshMilliseconds = 250;
    private const int TailCharacters = 16_384;
    private const int WideColumns = 100;
    private const int MaximumListColumns = 44;
    private const int MaximumStackedTasks = 4;

    private IReadOnlyList<BackgroundTaskSnapshot> _tasks = [];
    private int _index;
    private int _top;
    private int _rows = 1;
    private int _width;
    private string? _confirmationTaskId;
    private string? _loadedTaskId;
    private int _loadedEndOffset = -1;
    private bool _fullLog;
    private string _text = "";
    private List<string> _lines = [];
    private long _nextRefresh;

    private BackgroundTaskSnapshot? Selected => _tasks.Count == 0 ? null : _tasks[_index];
    internal bool Closed { get; private set; }
    internal bool Following { get; private set; } = true;
    internal string? Notice { get; set; }
    internal string? Copy { get; set; }
    internal string? StopId { get; set; }

    internal static bool IsShortcut(IInputEvent item) =>
        item is InputKey { Key: ConsoleKey.B, Modifiers: ConsoleModifiers.Control };

    internal bool Refresh(bool force = false)
    {
        if (!force && Environment.TickCount64 < _nextRefresh)
        {
            return false;
        }
        _nextRefresh = Environment.TickCount64 + RefreshMilliseconds;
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
            Following = true;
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
                _index = Math.Clamp(_index + (key == ConsoleKey.UpArrow ? -1 : 1), 0, _tasks.Count - 1);
                Following = true;
                break;
            case ConsoleKey.S when task.Status is BackgroundTaskStatus.Starting or BackgroundTaskStatus.Running:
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
            case ConsoleKey.End:
                Following = true;
                break;
            case ConsoleKey.Spacebar when !Following:
                Following = true;
                break;
            case ConsoleKey.Home:
                Pause(task);
                _top = 0;
                break;
            case ConsoleKey.PageUp:
                Scroll(task, -_rows);
                break;
            case ConsoleKey.PageDown:
                Scroll(task, _rows);
                break;
            case ConsoleKey.Spacebar:
                Pause(task);
                break;
            default:
                if (item is InputWheel wheel)
                {
                    Scroll(task, -wheel.Delta);
                }
                break;
        }
    }

    private void Pause(BackgroundTaskSnapshot task)
    {
        if (!Following)
        {
            return;
        }
        Load(task, full: true);
        _top = Math.Max(0, _lines.Count - _rows);
        Following = false;
    }

    private void Scroll(BackgroundTaskSnapshot task, int delta)
    {
        Pause(task);
        _top = Math.Clamp(_top + delta, 0, Math.Max(0, _lines.Count - _rows));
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
        if (full)
        {
            _text = TerminalText.Sanitize("$ " + task.Command + "\n" + task.WorkingDirectory) + "\n"
                + (task.LogStartOffset > 0 ? "[Earlier output expired]\n" : "") + _text;
        }
        Wrap();
    }

    private void Wrap() => _lines = TextWidth.Wrap(TextWidth.ExpandTabs(_text.TrimEnd('\n')), _width);

    private static string StatusLabel(BackgroundTaskStatus status) =>
        status == BackgroundTaskStatus.TimedOut ? "Timed Out" : status.ToString();

    internal IReadOnlyList<PaintLine> Paint(int width, int height)
    {
        var frame = Enumerable.Repeat(PaintLine.Blank, height).ToArray();
        PaintLine Line(string style, string text, int size) =>
            PaintLine.Colored(style, TextWidth.Truncate(TerminalText.SanitizeLine(text), size));
        var taskCount = _tasks.Count == 1 ? "1 Task" : $"{_tasks.Count} Tasks";
        frame[0] = Line(Theme.Accent, $"  Background Bash    {taskCount}", width);
        frame[^1] = Line(Theme.Muted, "  ↑/↓ Select   PgUp/PgDn Scroll   Space Pause/Resume   Home Details   End Live", width);
        frame[^2] = Line(Theme.Chrome, _confirmationTaskId is null
            ? Notice ?? "  S Stop   C Copy Log   Esc Close"
            : $"  Stop {_confirmationTaskId} and its children?  Y Confirm   N Cancel", width);
        if (Selected is not { } task)
        {
            frame[3] = Line(Theme.Muted, "  No background tasks in this session.", width);
            return frame;
        }

        var wide = width >= WideColumns;
        var left = wide ? Math.Min(MaximumListColumns, width / 3) : 0;
        var detail = width - left;
        var count = wide ? height - 4 : Math.Min(MaximumStackedTasks, _tasks.Count);
        var first = Math.Clamp(_index - count / 2, 0, Math.Max(0, _tasks.Count - count));
        for (var i = first; i < Math.Min(first + count, _tasks.Count); i++)
        {
            var entry = _tasks[i];
            var marker = i == _index ? "›" : " ";
            frame[2 + i - first] = Line(i == _index ? Theme.Selected : Theme.Muted,
                $" {marker} {StatusLabel(entry.Status),-9} {entry.Command}", wide ? left - 1 : width);
        }

        var start = wide ? 2 : 3 + count;
        void Write(int row, string style, string value)
        {
            var line = Line(style, "  " + value, detail);
            var before = frame[row];
            var gap = wide ? new string(' ', left - 1 - TextWidth.Measure(before.Plain)) + "│" : "";
            frame[row] = new(before.Markup + gap + line.Markup, before.Plain + gap + line.Plain);
        }

        var elapsed = (task.FinishedUtc ?? DateTimeOffset.UtcNow) - task.StartedUtc;
        elapsed = TimeSpan.FromSeconds(Math.Floor(elapsed.TotalSeconds));
        var exit = task.ExitCode is int code ? $"  Exit {code}" : "";
        Write(start, Theme.Accent, $"{task.TaskId}  {StatusLabel(task.Status)}{exit}  {elapsed:c}");
        Write(start + 1, Theme.Chrome, "$ " + task.Command);
        Write(start + 2, Theme.Muted, task.WorkingDirectory);
        Write(start + 3, Theme.Accent, Following ? "Output · Following" : "Output · Paused");
        _rows = height - start - 6;
        if (_width != detail - 2)
        {
            _width = detail - 2;
            Wrap();
        }
        if (Following || _loadedEndOffset < 0)
        {
            Load(task, !Following);
            _top = Math.Max(0, _lines.Count - _rows);
        }
        _top = Math.Min(_top, Math.Max(0, _lines.Count - _rows));
        for (var i = 0; i < _rows; i++)
        {
            Write(start + 4 + i, Theme.Chrome, _top + i < _lines.Count ? _lines[_top + i] : "");
        }
        return frame;
    }
}
