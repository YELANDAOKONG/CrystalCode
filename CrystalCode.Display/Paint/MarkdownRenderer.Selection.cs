using System.Globalization;
using System.Text;
using CrystalCode.Display.Transcript;

namespace CrystalCode.Display.Paint;

public sealed partial class MarkdownRenderer
{
    // Only a private, single-use renderer tracks source offsets. Shared renderers remain stateless.
    private MessageSelection? _map;
    private int[] _starts = [];
    private Dictionary<List<InlinePiece>, int[]>? _tableOffsets;
    private int _tableRow;

    internal static void Map(string text, int width, MessageSelection selection)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
        var renderer = new MarkdownRenderer(Theme.PaintStyle) { _map = selection, _starts = starts.ToArray() };
        renderer.RenderLines(text, width, null);
    }

    private void MapLiteral(string text, int line, int offset, int row, int column)
    {
        if (_map is not null)
        {
            AddSlice(text, row, column, Enumerable.Range(_starts[line] + offset, text.Length).ToArray(), 0);
        }
    }

    private void MapRows(List<PaintLine> lines, int first, string raw, int line, bool code = false)
    {
        if (_map is null || raw.Length == 0 || !code && IsHorizontalRule(raw))
        {
            return;
        }
        var indent = code ? 4 : 2;
        var repeat = false;
        var body = code ? raw : raw.Trim();
        var literal = code;
        if (!code && TryHeading(raw, out var level, out var title))
        {
            indent += Math.Min(4, level) + 1;
            body = title;
            literal = true;
        }
        else if (!code && TryBlockquote(raw, out var quote))
        {
            indent = 4;
            repeat = true;
            body = quote;
        }
        else if (!code && TryList(raw, out var prefix, out var item, out var ordered))
        {
            indent = ordered ? prefix.Length + 3 : 4;
            repeat = true;
            body = item;
        }
        if (body.Length == 0)
        {
            return;
        }
        var start = _starts[line];
        var offset = start + raw.LastIndexOf(body, StringComparison.Ordinal);
        var offsets = literal ? Enumerable.Range(offset, body.Length).ToArray() : InlineOffsets(body, offset);
        var cursor = 0;
        for (var row = first; row < lines.Count; row++)
        {
            var skip = repeat || row == first ? indent : 0;
            var plain = lines[row].Plain;
            if (plain.Length > skip)
            {
                AddSlice(plain[skip..], row, skip, offsets, cursor, offset > start ? start : null);
                cursor += plain.Length - skip;
            }
        }
    }

    private int[] InlineOffsets(string text, int offset, List<int>? positions = null)
    {
        int Position(int index) => positions is null ? offset + index : positions[offset + index];

        var offsets = new List<int>(text.Length);
        for (var i = 0; i < text.Length;)
        {
            if (TryStyle(text, i, out _, out var inner, out var after))
            {
                var delimiter = (after - i - inner.Length) / 2;
                _map!.Style(Position(i), Position(after), Position(i + delimiter), Position(after - delimiter));
                for (var j = i + delimiter; j < after - delimiter; j++)
                {
                    offsets.Add(Position(j));
                }
                i = after;
            }
            else
            {
                var next = NextMarker(text, i);
                for (var j = i; j < next; j++)
                {
                    offsets.Add(Position(j));
                }
                i = next;
            }
        }
        return offsets.ToArray();
    }

    private void AddSlice(string text, int row, int column, int[] offsets, int cursor, int? prefix = null)
    {
        for (var i = 0; i < text.Length;)
        {
            var length = StringInfo.GetNextTextElementLength(text.AsSpan(i));
            if (cursor + i + length > offsets.Length)
            {
                break;
            }
            var next = column + TextWidth.Measure(text.AsSpan(i, length));
            var start = cursor + i == 0 && prefix.HasValue ? prefix.Value : offsets[cursor + i];
            _map!.Add(row, column, next, start, offsets[cursor + i + length - 1] + 1);
            column = next;
            i += length;
        }
    }

    private void PrepareTable(ParsedTable table, string[] source, int start, int firstRow)
    {
        if (_map is null)
        {
            return;
        }
        _tableOffsets = [];
        _tableRow = firstRow;
        for (var i = -1; i < table.Rows.Length; i++)
        {
            var line = i < 0 ? start : start + i + 2;
            var cells = i < 0 ? table.Header : table.Rows[i];
            var raw = source[line];
            var positions = new List<int>();
            var decoded = new StringBuilder();
            for (var k = 0; k < raw.Length; k++)
            {
                if (raw[k] == '\\' && k + 1 < raw.Length && raw[k + 1] is '|' or '\\')
                {
                    k++;
                }
                positions.Add(_starts[line] + k);
                decoded.Append(raw[k]);
            }
            positions.Add(_starts[line] + raw.Length);
            var searchable = decoded.ToString();
            var cursor = 0;
            TrySplitRow(raw, out var values);
            for (var j = 0; j < cells.Length; j++)
            {
                var value = values[j];
                var position = searchable.IndexOf(value, cursor, StringComparison.Ordinal);
                if (position >= 0)
                {
                    _tableOffsets[cells[j].Pieces] = InlineOffsets(value, position, positions);
                    cursor = position + value.Length;
                }
            }
        }
    }

    private void MapTableSlice(List<InlinePiece> pieces, string slice, int start, int row, StringBuilder plain)
    {
        if (_tableOffsets is not null && _tableOffsets.TryGetValue(pieces, out var offsets))
        {
            AddSlice(slice, _tableRow + row, TextWidth.Measure(plain.ToString()), offsets, start);
        }
    }
}
