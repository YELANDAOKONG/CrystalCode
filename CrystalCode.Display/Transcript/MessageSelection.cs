using System.Globalization;
using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Transcript;

/// <summary>Built on demand for one committed message. Screen wrapping never inserts source breaks.</summary>
internal sealed class MessageSelection
{
    private readonly List<SelectionCell> _cells = [];
    private readonly string _source;
    private readonly int[] _offsets;
    private readonly List<(int Start, int End, int InnerStart, int InnerEnd)> _styles = [];
    private int _anchor;
    private int _caret;
    private bool _all;
    private bool _reordered;

    internal MessageSelection(MessageTarget target, int width)
    {
        Target = target;
        Width = width;
        var text = target.Entry.Text;
        _source = target.Entry.Markdown!;
        var sanitized = TerminalText.Sanitize(_source);
        if (_source.Replace("\r\n", "\n", StringComparison.Ordinal) != sanitized)
        {
            _source = sanitized;
        }
        _offsets = new int[text.Length + 1];
        Array.Fill(_offsets, -1);
        var sourceIndex = 0;
        for (var i = 0; i < text.Length && sourceIndex < _source.Length; i++)
        {
            if (_source.AsSpan(sourceIndex).StartsWith("\r\n", StringComparison.Ordinal))
            {
                sourceIndex++;
            }
            // Attachment labels are display-only, including any letters shared with the next text part.
            if (text[i] == '[' && _source[sourceIndex] != '[' && text.IndexOf(']', i) is var close && close > i
                && text.AsSpan(i, close - i).Contains(" #", StringComparison.Ordinal))
            {
                i = close;
                continue;
            }
            if (text[i] == _source[sourceIndex])
            {
                _offsets[i] = sourceIndex++;
            }
        }
        if (sourceIndex != _source.Length)
        {
            return;
        }
        if (target.Entry.Kind == TranscriptKind.Assistant)
        {
            MarkdownRenderer.Map(text, width, this);
            return;
        }
        var segments = new List<PanelLines.WrappedSegment>();
        PanelLines.Wrap(text, PanelLines.ContentWidth(PanelLines.PanelWidth(width)), 0, segments);
        for (var i = 0; i < Math.Min(segments.Count, target.Height - 2); i++)
        {
            var segment = segments[i];
            var limit = 4 + TextWidth.Measure(segment.Text);
            var column = 4;
            for (var j = segment.Start; j < text.Length && column < limit;)
            {
                var length = StringInfo.GetNextTextElementLength(text.AsSpan(j));
                var next = column + TextWidth.Measure(text.AsSpan(j, length));
                Add(i + 1, column, next, j, j + length);
                column = next;
                j += length;
            }
        }
    }

    internal MessageTarget Target { get; }
    internal int Width { get; }
    internal bool Empty => _cells.Count == 0;
    internal bool Marking { get; set; }
    internal int Row => Target.Row + _cells[Math.Min(_caret, _cells.Count - 1)].Row;

    internal void Add(int row, int column, int limit, int start, int end)
    {
        if (limit > column && start >= 0 && end <= _offsets.Length && end > start
            && _offsets[start] >= 0 && _offsets[end - 1] >= 0)
        {
            _reordered |= _cells.Count > 0 && _cells[^1].Start > _offsets[start];
            _cells.Add(new SelectionCell(row, column, limit, _offsets[start], _offsets[end - 1] + 1));
        }
    }

    internal void Style(int start, int end, int innerStart, int innerEnd)
    {
        if (innerStart < innerEnd && _offsets[start] >= 0 && _offsets[end - 1] >= 0)
        {
            _styles.Add((_offsets[start], _offsets[end - 1] + 1, _offsets[innerStart], _offsets[innerEnd - 1] + 1));
        }
    }

    internal int Hit(int row, int column)
    {
        var low = 0;
        var high = _cells.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            var cell = _cells[middle];
            if (cell.Row < row || cell.Row == row && cell.Limit <= column)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low > 0 && (low == _cells.Count || _cells[low].Row > row) ? low - 1 : low;
    }

    internal bool Contains(int row, int column)
    {
        var index = Hit(row, column);
        var cell = _cells[index];
        return index >= First && index <= Last && cell.Row == row && column >= cell.Column && column < cell.Limit;
    }

    internal bool AtEdge(ConsoleKey key) => key switch
    {
        ConsoleKey.UpArrow => Row == Target.Row + _cells[0].Row,
        ConsoleKey.DownArrow => Row == Target.Row + _cells[^1].Row,
        _ => false
    };

    internal void Drag(int origin, int end)
    {
        _all = false;
        Marking = false;
        _anchor = origin <= end ? origin : origin + 1;
        _caret = origin <= end ? end + 1 : end;
    }

    internal void Move(ConsoleKey key, bool extend)
    {
        if (key is not (ConsoleKey.LeftArrow or ConsoleKey.RightArrow or ConsoleKey.Home or ConsoleKey.End
            or ConsoleKey.UpArrow or ConsoleKey.DownArrow))
        {
            return;
        }
        _all = false;
        var index = Math.Min(_caret, _cells.Count - 1);
        var current = _cells[index];
        var before = Hit(current.Row, 0) - 1;
        var after = Hit(current.Row, int.MaxValue) + 1;
        _caret = key switch
        {
            ConsoleKey.LeftArrow => Math.Max(0, _caret - 1),
            ConsoleKey.RightArrow => Math.Min(_cells.Count, _caret + 1),
            ConsoleKey.Home => Hit(current.Row, 0),
            ConsoleKey.End => extend || Marking ? after : after - 1,
            ConsoleKey.UpArrow => before < 0 ? 0 : Hit(_cells[before].Row, current.Column),
            ConsoleKey.DownArrow => after == _cells.Count ? _cells.Count : Hit(_cells[after].Row, current.Column),
            _ => _caret
        };
        if (!extend && !Marking)
        {
            _anchor = _caret;
        }
    }

    internal void SelectAll()
    {
        _all = Target.Entry.Kind == TranscriptKind.Assistant || _cells[^1].End == _source.TrimEnd().Length;
        _anchor = 0;
        _caret = _cells.Count;
    }

    private int First => Math.Min(Math.Min(_anchor, _caret), _cells.Count - 1);
    private int Last => Math.Max(First, Math.Max(_anchor, _caret) - 1);

    internal string Copy()
    {
        if (_all)
        {
            return _source;
        }
        if (!_reordered)
        {
            return Slice(_cells[First].Start, _cells[Last].End);
        }

        // Wrapped columns interleave on screen. Restore source order but never span
        // an unselected fragment just because it falls between two selected cells.
        var pieces = new List<string>();
        var start = -1;
        var end = 0;
        foreach (var index in Enumerable.Range(0, _cells.Count).OrderBy(i => _cells[i].Start))
        {
            if (index >= First && index <= Last)
            {
                if (start < 0)
                {
                    start = _cells[index].Start;
                }
                end = _cells[index].End;
            }
            else if (start >= 0)
            {
                pieces.Add(Slice(start, end));
                start = -1;
            }
        }
        if (start >= 0)
        {
            pieces.Add(Slice(start, end));
        }
        return string.Join('\n', pieces);
    }

    private string Slice(int start, int end)
    {
        foreach (var style in _styles)
        {
            if (start <= style.InnerStart && end >= style.InnerEnd)
            {
                start = Math.Min(start, style.Start);
                end = Math.Max(end, style.End);
            }
        }
        return end > start ? _source[start..end] : string.Empty;
    }

    internal void Highlight(PaintLine[] lines, int top)
    {
        var last = Last;
        for (var i = Math.Max(First, Hit(-top, 0)); i <= last;)
        {
            var first = _cells[i];
            var row = first.Row + top;
            if (row >= lines.Length)
            {
                break;
            }
            var end = i;
            while (end < last && _cells[end + 1].Row == first.Row && _cells[end + 1].Column == _cells[end].Limit)
            {
                end++;
            }
            if (row >= 0)
            {
                lines[row] = lines[row].Highlight(first.Column, _cells[end].Limit);
            }
            i = end + 1;
        }
    }
}
