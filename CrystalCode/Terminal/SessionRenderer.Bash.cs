using CrystalCode.Display.Paint;
using CrystalCode.Engine.Tools.Shell;

namespace CrystalCode.Terminal;

public sealed partial class SessionRenderer
{
    internal Func<IReadOnlyList<BashPreview>>? ReadBash { get; set; }

    private BashPreview[] _bash = [];
    private long _nextBashRead;
    private int _bashIndex;
    private bool? _bashExpanded;

    private bool BashExpanded => _bashExpanded ?? _log.Layout?.BashPreview == "expanded";

    internal bool RefreshBash()
    {
        if (ReadBash is null || _log.Layout is not { } layout)
        {
            return false;
        }
        if (Environment.TickCount64 < _nextBashRead)
        {
            return false;
        }
        _nextBashRead = Environment.TickCount64 + layout.BashRefreshMs;
        BashPreview[] next = layout.BashPreview == "off" ? []
            : [.. ReadBash().Where(item => !item.Background)];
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
