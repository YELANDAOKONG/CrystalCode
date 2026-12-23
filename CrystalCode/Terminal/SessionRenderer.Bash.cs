using CrystalCode.Display.Paint;
using CrystalCode.Engine.Tools.Shell;

namespace CrystalCode.Terminal;

public sealed partial class SessionRenderer
{
    internal Func<IReadOnlyList<BashPreview>>? ReadBash { get; set; }

    private const int BashRevealDelayMs = 300;
    private readonly Dictionary<string, long> _bashRevealAt = new(StringComparer.Ordinal);
    private long _nextBashReveal = long.MaxValue;
    private BashPreview[] _bash = [];
    private int _bashDirty = 1;
    private int _tasksDirty;
    private readonly HashSet<string> _runningTasks = new(StringComparer.Ordinal);

    private int _bashIndex;
    private bool? _bashExpanded;

    private bool BashExpanded => _bashExpanded ?? _log.Layout?.BashPreview == "expanded";

    internal void InvalidateBash() => Interlocked.Exchange(ref _bashDirty, 1);
    internal void OnBackgroundTaskChanged(BackgroundTaskSnapshot task)
    {
        Interlocked.Exchange(ref _tasksDirty, 1);
        lock (_gate)
        {
            var changed = task.Status is BackgroundTaskStatus.Starting or BackgroundTaskStatus.Running
                ? _runningTasks.Add(task.TaskId) : _runningTasks.Remove(task.TaskId);
            if (changed)
            {
                _chrome.BackgroundBashRunning = _runningTasks.Count;
                if (_chrome.CustomStatusLine)
                {
                    PaintUnlocked(force: false);
                }
            }
        }
    }

    internal bool BashFrameDue(long now)
    {
        if (BashPage is { } page)
        {
            return Interlocked.Exchange(ref _tasksDirty, 0) != 0 ? page.Refresh() : page.AnimationDue();
        }
        if (Interlocked.Exchange(ref _bashDirty, 0) == 0 && now < _nextBashReveal)
        {
            return false;
        }
        return RefreshBash(now);
    }

    private bool RefreshBash(long now)
    {
        if (ReadBash is null || _log.Layout is not { } layout)
        {
            return false;
        }
        IReadOnlyList<BashPreview> active = layout.BashPreview == "off" ? [] : ReadBash();
        foreach (var id in _bashRevealAt.Keys)
        {
            if (!active.Any(item => !item.Background && item.Id == id))
            {
                _bashRevealAt.Remove(id);
            }
        }

        // Recheck the live registry at the deadline even for a silent command.
        _nextBashReveal = long.MaxValue;
        var visible = new List<BashPreview>();
        foreach (var item in active)
        {
            if (item.Background)
            {
                continue;
            }
            if (!_bashRevealAt.TryGetValue(item.Id, out var deadline))
            {
                deadline = now + BashRevealDelayMs;
                _bashRevealAt.Add(item.Id, deadline);
            }
            if (deadline > now)
            {
                _nextBashReveal = Math.Min(_nextBashReveal, deadline);
                continue;
            }
            visible.Add(item);
        }
        var next = visible.ToArray();
        if (_bash.SequenceEqual(next))
        {
            return false;
        }
        if (_bashExpanded.HasValue && _bash.Length > 0)
        {
            var current = _bash[_bashIndex];
            _bashIndex = Array.FindIndex(next, item => item.Id == current.Id);
            if (_bashIndex < 0)
            {
                _bashIndex = 0;
                _bashExpanded = null;
            }
        }
        _bash = next;
        return true;
    }

    internal void CycleBash()
    {
        if (_bash.Length == 0)
        {
            return;
        }
        if (BashExpanded)
        {
            _bashIndex = (_bashIndex + 1) % _bash.Length;
            _bashExpanded = _bashIndex != 0;
            return;
        }
        _bashExpanded = true;
    }

    internal IReadOnlyList<PaintLine> BashLines(int width)
    {
        if (ChildViewActive || _bash.Length == 0 || _log.Layout is not { } layout || layout.BashPreview == "off")
        {
            return [];
        }
        var item = _bash[_bashIndex];
        var action = BashExpanded switch
        {
            false => "Expand",
            true when _bashIndex + 1 < _bash.Length => "Next",
            _ => "Fold"
        };
        var label = $"  Bash {_bashIndex + 1}/{_bash.Length}  F2 {action}  ";
        var text = TerminalText.Sanitize(item.Text).TrimEnd('\n');
        var lines = text.Length == 0 ? ["Waiting for output..."] : text.Split('\n');
        if (!BashExpanded)
        {
            return [PaintLine.Colored(Theme.Muted, TextWidth.Truncate(label + lines[^1], width))];
        }

        var rows = new List<PaintLine>
        {
            PaintLine.Colored(Theme.Accent, TextWidth.Truncate(label + TerminalText.SanitizeLine(item.Id), width))
        };
        foreach (var line in lines.TakeLast(layout.BashPreviewLines))
        {
            rows.Add(PaintLine.Colored(Theme.Muted, TextWidth.Truncate("  " + line, width)));
        }
        return rows;
    }
}
