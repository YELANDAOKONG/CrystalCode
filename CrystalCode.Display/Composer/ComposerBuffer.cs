using System.Globalization;
using System.Text;

using CrystalCode.Display.Input;
using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Composer;

/// <summary>
/// Multiline prompt buffer. No console writes.
/// </summary>
public sealed class ComposerBuffer
{
    private const int MaximumHistory = 200;
    private const int BorderedMinimumRows = 3;
    private readonly StringBuilder _text = new();
    private readonly List<string> _history = [];
    private readonly List<ComposerAttachment> _attachments = [];
    private int? _selectedAttachment;
    private bool _insertBeforeAttachments;
    private int _cursor;
    private int _historyIndex;
    private ComposerDraft _draft = ComposerDraft.Literal(string.Empty);
    private int _draftCursor;
    private bool _draftInsertBeforeAttachments;
    private int _bodyWidth = 80;
    private int _paintedTextTop;
    private int _paintedTextLeft;
    private int _paintedFirstRow;
    private int _paintedTextRows;

    public bool PlanMode { get; set; }

    /// <summary>
    /// Name of the active custom mode, or null while Plan or Work is active.
    /// </summary>
    public string? CustomMode { get; set; }

    /// <summary>
    /// False drops the mode prompt so the text uses the full row width.
    /// </summary>
    public bool ShowPrompt { get; set; } = true;

    public string Placeholder { get; set; } = "Ask anything... (Tab: switch mode, /: commands, ?: help)";

    public string Text => _text.ToString();

    public ComposerDraft Draft => new(Text, [.. _attachments]);

    public int AttachmentCount => _attachments.Count;

    public int Cursor => _cursor;

    public bool IsEmpty => _text.Length == 0 && _attachments.Count == 0;

    public bool BrowsingHistory => _historyIndex < _history.Count;

    public ComposerAction Handle(ConsoleKeyInfo key) =>
        Handle(InputKey.From(key));

    public ComposerAction Handle(InputKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (HandleAttachmentKey(key))
        {
            return ComposerAction.None;
        }

        if (key.Key == ConsoleKey.Tab || key.KeyChar == '\t')
        {
            return key.Modifiers.HasFlag(ConsoleModifiers.Shift)
                ? ComposerAction.CycleModeBackward
                : ComposerAction.CycleMode;
        }

        if (IsNewline(key))
        {
            Insert("\n");
            return ComposerAction.None;
        }

        if (key.Key == ConsoleKey.Enter || key.KeyChar == '\r')
        {
            if (TryConsumeBackslashNewline())
            {
                return ComposerAction.None;
            }

            return ComposerAction.Submit;
        }

        if (key.KeyChar == '?' && IsEmpty)
        {
            return ComposerAction.ShowHelp;
        }

        var isAlt = key.Modifiers.HasFlag(ConsoleModifiers.Alt);
        var isCtrl = key.Modifiers.HasFlag(ConsoleModifiers.Control);

        if (key.Key == ConsoleKey.V && isCtrl && !isAlt)
        {
            return ComposerAction.PasteAttachment;
        }

        switch (key.Key)
        {
            case ConsoleKey.Backspace when ComposerKeys.IsWordDeleteLeft(key):
                DeleteWordLeft();
                break;
            case ConsoleKey.Backspace:
            case ConsoleKey.H when isCtrl && !isAlt:
                DeleteLeft();
                break;
            case ConsoleKey.Delete when isAlt || isCtrl:
                DeleteWordRight();
                break;
            case ConsoleKey.Delete:
                DeleteRight();
                break;
            case ConsoleKey.B when isAlt:
            case ConsoleKey.LeftArrow when isCtrl || isAlt:
                MoveCursor(WordLeft(), beforeAttachments: true);
                break;
            case ConsoleKey.F when isAlt:
            case ConsoleKey.RightArrow when isCtrl || isAlt:
                MoveCursor(WordRight(), beforeAttachments: false);
                break;
            case ConsoleKey.LeftArrow:
                MoveCursor(TextWidth.MoveLeft(Text, _cursor), beforeAttachments: true);
                break;
            case ConsoleKey.RightArrow:
                MoveCursor(TextWidth.MoveRight(Text, _cursor), beforeAttachments: false);
                break;
            case ConsoleKey.Home:
            case ConsoleKey.A when isCtrl:
                MoveCursor(LineStart(), beforeAttachments: true);
                break;
            case ConsoleKey.End:
            case ConsoleKey.E when isCtrl:
                MoveCursor(LineEnd(), beforeAttachments: false);
                break;
            case ConsoleKey.UpArrow:
                MoveVerticalOrRecall(-1);
                break;
            case ConsoleKey.P when isCtrl:
                RecallHistory(-1);
                break;
            case ConsoleKey.DownArrow:
                MoveVerticalOrRecall(1);
                break;
            case ConsoleKey.N when isCtrl:
                RecallHistory(1);
                break;
            case ConsoleKey.Escape:
                Clear();
                break;
            case ConsoleKey.U when isCtrl:
                DeleteToLineStart();
                break;
            case ConsoleKey.K when isCtrl:
                DeleteToLineEnd();
                break;
            case ConsoleKey.W when isCtrl:
                DeleteWordLeft();
                break;
            case ConsoleKey.D when isAlt:
                DeleteWordRight();
                break;
            default:
                if (key.KeyChar is '\b' or '\u007f')
                {
                    DeleteLeft();
                    break;
                }

                if (!char.IsControl(key.KeyChar))
                {
                    Insert(key.KeyChar.ToString());
                }

                break;
        }

        return ComposerAction.None;
    }

    public void Replace(ComposerDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        DetachHistoryNavigation();
        _text.Clear();
        _text.Append(draft.Text);
        _attachments.Clear();
        _attachments.AddRange(draft.Attachments);
        _selectedAttachment = null;
        MoveCursor(_text.Length, beforeAttachments: false);
    }

    public void ReplaceText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Replace(new ComposerDraft(text,
            [.. _attachments.Select(attachment => attachment with { Offset = Math.Min(attachment.Offset, text.Length) })]));
    }

    public void Insert(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return;
        }

        DetachHistoryNavigation();
        _selectedAttachment = null;
        for (var index = 0; index < _attachments.Count; index++)
        {
            var attachment = _attachments[index];
            if (attachment.Offset > _cursor || attachment.Offset == _cursor && _insertBeforeAttachments)
            {
                _attachments[index] = attachment with { Offset = attachment.Offset + text.Length };
            }
        }

        _text.Insert(_cursor, text);
        _cursor += text.Length;
    }

    public void InsertAttachment(string kind, int number)
    {
        DetachHistoryNavigation();
        var index = _attachments.FindIndex(attachment => attachment.Offset > _cursor
            || attachment.Offset == _cursor && _insertBeforeAttachments);
        _attachments.Insert(index < 0 ? _attachments.Count : index, new ComposerAttachment(_cursor, kind, number));
        _selectedAttachment = null;
        _insertBeforeAttachments = false;
    }

    public void Clear()
    {
        Replace(ComposerDraft.Literal(string.Empty));
        _draft = ComposerDraft.Literal(string.Empty);
        _draftCursor = 0;
    }

    public void SeedHistory(IEnumerable<string> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry)
                || (_history.Count > 0
                    && string.Equals(_history[^1], entry, StringComparison.Ordinal)))
            {
                continue;
            }

            _history.Add(entry);
            if (_history.Count > MaximumHistory)
            {
                _history.RemoveAt(0);
            }
        }

        _historyIndex = _history.Count;
    }

    public void ForgetAttachments()
    {
        _attachments.Clear();
        _selectedAttachment = null;
        _historyIndex = _history.Count;
        _draft = Draft;
        _draftCursor = _cursor;
    }

    public void RememberAndClearText()
    {
        var value = Text;
        if (!string.IsNullOrWhiteSpace(value)
            && (_history.Count == 0 || !string.Equals(_history[^1], value, StringComparison.Ordinal)))
        {
            _history.Add(value);
            if (_history.Count > MaximumHistory)
            {
                _history.RemoveAt(0);
            }
        }

        _historyIndex = _history.Count;
        ClearText();
    }

    public void ClearText() => ReplaceText(string.Empty);

    public ComposerView Project(int width, int maxRows)
    {
        var showAttachments = _attachments.Count > 0 && maxRows > 1;
        if (showAttachments)
        {
            maxRows--;
        }

        var mode = string.IsNullOrEmpty(CustomMode) ? PlanMode ? "Plan" : "Work" : CustomMode;
        var promptPlain = ShowPrompt ? mode + " > " : string.Empty;
        var promptColumns = TextWidth.Measure(promptPlain);
        var bodyWidth = Math.Max(width - promptColumns - 1, 8);
        _bodyWidth = bodyWidth;
        var text = Text;
        var wrapped = TextWidth.Wrap(text, bodyWidth);
        if (wrapped.Count == 0)
        {
            wrapped.Add(string.Empty);
        }

        // The decision uses the unframed wrap only, so the frame cannot flip
        // on and off as the narrower or wider body re-wraps.
        if (ShowPrompt && wrapped.Count >= BorderedMinimumRows && maxRows >= BorderedMinimumRows)
        {
            return ProjectBordered(text, width, maxRows, mode, showAttachments);
        }

        var (cursorRow, cursorBody) = MapCursor(text, _cursor, bodyWidth);
        var lines = new List<PaintLine>(wrapped.Count);
        var modeColor = !string.IsNullOrEmpty(CustomMode) ? Theme.Custom : PlanMode ? Theme.Plan : Theme.Work;

        for (var i = 0; i < wrapped.Count; i++)
        {
            var body = wrapped[i];
            var displayBody = TextWidth.ExpandTabs(body);
            var bodyMarkup = MarkupText.Escape(displayBody);
            if (i == 0)
            {
                if (string.IsNullOrEmpty(text))
                {
                    var availableWidth = Math.Max(width - promptColumns, 0);
                    var truncatedPlaceholder = TextWidth.Truncate(Placeholder, availableWidth);
                    var plain = promptPlain + truncatedPlaceholder;
                    var markup = PromptMarkup(mode, modeColor)
                        + $"[{Theme.Semantic("placeholder", Theme.Muted)}]{MarkupText.Escape(truncatedPlaceholder)}[/]";
                    lines.Add(new PaintLine(markup, plain));
                }
                else
                {
                    var plain = promptPlain + displayBody;
                    var markup = PromptMarkup(mode, modeColor) + bodyMarkup;
                    lines.Add(new PaintLine(markup, plain));
                }
            }
            else
            {
                var plain = new string(' ', promptColumns) + displayBody;
                lines.Add(new PaintLine(MarkupText.Escape(new string(' ', promptColumns))
                    + bodyMarkup, plain));
            }
        }

        maxRows = Math.Max(1, maxRows);
        var totalRows = lines.Count;
        var firstRow = 0;
        if (lines.Count > maxRows)
        {
            var start = cursorRow < maxRows ? 0 : cursorRow - maxRows + 1;
            start = Math.Clamp(start, 0, lines.Count - maxRows);
            lines = lines.GetRange(start, maxRows);
            cursorRow -= start;
            firstRow = start;
        }

        _paintedTextTop = showAttachments ? 1 : 0;
        _paintedTextLeft = promptColumns;
        _paintedFirstRow = firstRow;
        _paintedTextRows = lines.Count;
        var view = new ComposerView(lines, cursorRow, promptColumns + cursorBody, totalRows, firstRow);
        return showAttachments ? WithAttachmentRow(view, PaintAttachments(width), row: 0) : view;
    }

    private ComposerView ProjectBordered(string text, int width, int maxRows, string mode, bool showAttachments)
    {
        var inner = Math.Max(width - 4, 1);
        var bodyWidth = Math.Max(inner - 1, 8);
        _bodyWidth = bodyWidth;
        var wrapped = TextWidth.Wrap(text, bodyWidth);
        var (cursorRow, cursorBody) = MapCursor(text, _cursor, bodyWidth);
        var modeColor = !string.IsNullOrEmpty(CustomMode) ? Theme.Custom : PlanMode ? Theme.Plan : Theme.Work;

        var body = new List<PaintLine>(wrapped.Count);
        foreach (var row in wrapped)
        {
            var plain = TextWidth.ExpandTabs(row);
            var content = new PaintLine(MarkupText.Escape(plain), plain).Fit(inner);
            body.Add(FrameRow(content, inner));
        }

        _paintedTextTop = showAttachments ? 2 : 1;
        _paintedTextLeft = 2;
        _paintedFirstRow = 0;
        var bodyRows = Math.Max(1, maxRows - 2);
        if (body.Count > bodyRows)
        {
            var start = cursorRow < bodyRows ? 0 : cursorRow - bodyRows + 1;
            start = Math.Clamp(start, 0, body.Count - bodyRows);
            _paintedFirstRow = start;
            body = body.GetRange(start, bodyRows);
            cursorRow -= start;
        }

        var label = TextWidth.Truncate(mode, Math.Max(0, width - 6));
        var dashes = new string('\u2500', Math.Max(0, width - 5 - TextWidth.Measure(label)));
        var top = new PaintLine(
            BorderMarkup("\u256d\u2500 ") + $"[{modeColor} bold]{MarkupText.Escape(label)}[/]"
                + BorderMarkup(" " + dashes + "\u256e"),
            "\u256d\u2500 " + label + " " + dashes + "\u256e");
        var bottomPlain = "\u2570" + new string('\u2500', Math.Max(0, width - 2)) + "\u256f";
        var lines = new List<PaintLine>(body.Count + 2) { top };
        lines.AddRange(body);
        lines.Add(new PaintLine(BorderMarkup(bottomPlain), bottomPlain));
        _paintedTextRows = body.Count;
        var view = new ComposerView(lines, cursorRow + 1, cursorBody + 2);
        if (!showAttachments)
        {
            return view;
        }

        var (line, column) = PaintAttachments(inner);
        return WithAttachmentRow(view, (FrameRow(line, inner), column + 2), row: 1);
    }

    private ComposerView WithAttachmentRow(ComposerView view, (PaintLine Line, int CursorColumn) attachments, int row) =>
        view with
        {
            Lines = [.. view.Lines.Take(row), attachments.Line, .. view.Lines.Skip(row)],
            CursorRow = _selectedAttachment is not null ? row : view.CursorRow + 1,
            CursorColumn = _selectedAttachment is not null ? attachments.CursorColumn : view.CursorColumn,
            TotalRows = view.TotalRows + 1
        };

    private static PaintLine FrameRow(PaintLine content, int inner)
    {
        var padding = new string(' ', Math.Max(0, inner - TextWidth.Measure(content.Plain)));
        return new PaintLine(
            BorderMarkup("\u2502 ") + content.Markup + padding + BorderMarkup(" \u2502"),
            "\u2502 " + content.Plain + padding + " \u2502");
    }

    private static string BorderMarkup(string text) =>
        $"[{Theme.Semantic("composerBorder", Theme.Chrome)}]{MarkupText.Escape(text)}[/]";

    private string PromptMarkup(string mode, string modeColor) =>
        ShowPrompt
            ? $"[{modeColor} bold]{MarkupText.Escape(mode)}[/][{Theme.Semantic("prompt", Theme.Chrome)}] > [/]"
            : string.Empty;

    private static bool IsNewline(InputKey key)
    {
        // Unix ReadKey reports Ctrl+J as Enter with LF. It still inserts a newline.
        if (key.Modifiers.HasFlag(ConsoleModifiers.Control)
            && (key.Key == ConsoleKey.J || key.KeyChar == '\n'))
        {
            return true;
        }

        if ((key.Key == ConsoleKey.Enter || key.KeyChar == '\r')
            && key.Modifiers.HasFlag(ConsoleModifiers.Shift))
        {
            return true;
        }

        return key.KeyChar == '\n' && key.Key != ConsoleKey.Enter;
    }

    private bool TryConsumeBackslashNewline()
    {
        if (_cursor == 0 || _text[_cursor - 1] != '\\')
        {
            return false;
        }

        DeleteRange(_cursor - 1, _cursor);
        Insert("\n");
        return true;
    }

    private void DeleteLeft()
    {
        if (_cursor == 0)
        {
            return;
        }

        var from = TextWidth.MoveLeft(Text, _cursor);
        DeleteRange(from, _cursor);
    }

    private void DeleteRight()
    {
        if (_cursor >= _text.Length)
        {
            return;
        }

        var to = TextWidth.MoveRight(Text, _cursor);
        DeleteRange(_cursor, to);
    }

    private void DeleteWordRight()
    {
        if (_cursor >= _text.Length)
        {
            return;
        }

        var to = WordRight();
        DeleteRange(_cursor, to);
    }

    private void DeleteToLineStart()
    {
        var start = LineStart();
        if (start == _cursor)
        {
            return;
        }

        DeleteRange(start, _cursor);
    }

    private void DeleteToLineEnd()
    {
        var end = LineEnd();
        if (end == _cursor)
        {
            return;
        }

        DeleteRange(_cursor, end);
    }

    private void DeleteWordLeft()
    {
        var from = WordLeft();
        if (from == _cursor)
        {
            return;
        }

        DeleteRange(from, _cursor);
    }

    private void DeleteRange(int from, int to)
    {
        DetachHistoryNavigation();
        _text.Remove(from, to - from);
        for (var index = 0; index < _attachments.Count; index++)
        {
            var attachment = _attachments[index];
            if (attachment.Offset > from)
            {
                _attachments[index] = attachment with { Offset = Math.Max(from, attachment.Offset - (to - from)) };
            }
        }

        MoveCursor(from, beforeAttachments: false);
    }

    private void MoveCursor(int position, bool beforeAttachments)
    {
        _cursor = position;
        _insertBeforeAttachments = beforeAttachments;
    }

    private int LineStart()
    {
        var text = Text;
        var index = _cursor;
        while (index > 0 && text[index - 1] != '\n')
        {
            index--;
        }

        return index;
    }

    private int LineEnd()
    {
        var text = Text;
        var index = _cursor;
        while (index < text.Length && text[index] != '\n')
        {
            index++;
        }

        return index;
    }

    private int WordLeft()
    {
        var text = Text;
        var index = _cursor;
        while (index > 0 && char.IsWhiteSpace(text[index - 1]))
        {
            index--;
        }

        while (index > 0 && !char.IsWhiteSpace(text[index - 1]))
        {
            index--;
        }

        return index;
    }

    private int WordRight()
    {
        var text = Text;
        var index = _cursor;
        while (index < text.Length && !char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        return index;
    }

    private void RecallHistory(int delta)
    {
        if (_history.Count == 0)
        {
            return;
        }

        if (_historyIndex == _history.Count)
        {
            _draft = Draft;
            _draftCursor = _cursor;
            _draftInsertBeforeAttachments = _insertBeforeAttachments;
        }

        var next = _historyIndex + delta;
        if (next < 0 || next > _history.Count)
        {
            return;
        }

        _historyIndex = next;
        _text.Clear();
        _text.Append(_historyIndex == _history.Count ? _draft.Text : _history[_historyIndex]);
        _attachments.Clear();
        if (_historyIndex == _history.Count)
        {
            _attachments.AddRange(_draft.Attachments);
        }

        MoveCursor(_historyIndex == _history.Count ? _draftCursor : delta < 0 ? 0 : _text.Length,
            beforeAttachments: _historyIndex == _history.Count ? _draftInsertBeforeAttachments : delta < 0);
    }

    private void MoveVerticalOrRecall(int delta)
    {
        var text = Text;
        var (row, column) = MapCursor(text, _cursor, _bodyWidth);
        var lastRow = MapCursor(text, text.Length, _bodyWidth).Row;
        var targetRow = row + delta;
        if (targetRow < 0 && _attachments.Count > 0)
        {
            _selectedAttachment = 0;
            return;
        }

        if (targetRow < 0 || targetRow > lastRow)
        {
            RecallHistory(delta);
            return;
        }

        MoveToCell(text, targetRow, column, delta < 0);
    }

    internal void Click(int row, int column)
    {
        var body = row - _paintedTextTop;
        if ((uint)body < (uint)_paintedTextRows)
        {
            _selectedAttachment = null;
            MoveToCell(Text, body + _paintedFirstRow, Math.Max(0, column - _paintedTextLeft), false);
        }
    }

    private void MoveToCell(string text, int targetRow, int column, bool beforeAttachments)
    {
        var candidate = _cursor;
        var distance = int.MaxValue;
        var offset = 0;
        var visualRow = 0;
        var visualColumn = 0;
        while (true)
        {
            if (visualRow == targetRow)
            {
                var nextDistance = Math.Abs(visualColumn - column);
                if (nextDistance < distance)
                {
                    candidate = offset;
                    distance = nextDistance;
                }
            }

            if (offset == text.Length)
            {
                break;
            }

            if (text[offset] == '\n')
            {
                visualRow++;
                visualColumn = 0;
                offset++;
                continue;
            }

            var next = offset + StringInfo.GetNextTextElementLength(text, offset);
            var width = TextWidth.Measure(text.AsSpan(offset, next - offset));
            if (visualColumn + width > _bodyWidth && visualColumn > 0)
            {
                visualRow++;
                visualColumn = 0;
            }

            visualColumn += width;
            offset = next;
        }

        MoveCursor(candidate, beforeAttachments);
    }

    private void DetachHistoryNavigation()
    {
        if (_historyIndex == _history.Count)
        {
            return;
        }

        _historyIndex = _history.Count;
        _draft = Draft;
        _draftCursor = _cursor;
    }

    private static (int Row, int Column) MapCursor(string text, int cursor, int bodyWidth)
    {
        var row = 0;
        var column = 0;
        var index = 0;
        while (index < cursor && index < text.Length)
        {
            if (text[index] == '\n')
            {
                row++;
                column = 0;
                index++;
                continue;
            }

            var next = TextWidth.MoveRight(text, index);
            var width = TextWidth.Measure(text.AsSpan(index, next - index));
            if (column + width > bodyWidth && column > 0)
            {
                row++;
                column = 0;
            }

            column += width;
            index = next;
        }

        return (row, column);
    }

    private bool HandleAttachmentKey(InputKey key)
    {
        if (_selectedAttachment is not int selected)
        {
            return false;
        }

        switch (key.Key)
        {
            case ConsoleKey.LeftArrow:
                _selectedAttachment = Math.Max(0, selected - 1);
                return true;
            case ConsoleKey.RightArrow:
                _selectedAttachment = Math.Min(_attachments.Count - 1, selected + 1);
                return true;
            case ConsoleKey.Backspace or ConsoleKey.Delete:
                DetachHistoryNavigation();
                _attachments.RemoveAt(selected);
                _selectedAttachment = _attachments.Count == 0 ? null : Math.Min(selected, _attachments.Count - 1);
                return true;
            case ConsoleKey.DownArrow or ConsoleKey.Escape:
                _selectedAttachment = null;
                return true;
            case ConsoleKey.UpArrow:
                return true;
            default:
                _selectedAttachment = null;
                return false;
        }
    }

    private (PaintLine Line, int CursorColumn) PaintAttachments(int width)
    {
        const string heading = "Attachments: ";
        var labels = _attachments.Select(attachment => attachment.Label).ToArray();
        var prefix = width >= heading.Length + labels[_selectedAttachment.GetValueOrDefault()].Length
            ? heading
            : string.Empty;
        var total = prefix.Length + labels.Sum(label => label.Length) + labels.Length - 1;
        var start = total > width ? _selectedAttachment.GetValueOrDefault() : 0;
        var plain = new StringBuilder(prefix);
        var markup = new StringBuilder();
        if (prefix.Length > 0)
        {
            markup.Append($"[{Theme.Muted}]{prefix}[/]");
        }

        var cursor = 0;
        for (var index = start; index < labels.Length; index++)
        {
            var separator = index == start ? string.Empty : " ";
            var label = labels[index];
            var remaining = labels.Length - index - 1;
            var overflow = remaining > 0 ? $" +{remaining}" : string.Empty;
            var available = width - plain.Length - separator.Length;
            if (index > start && label.Length + overflow.Length > available)
            {
                var hidden = $" +{remaining + 1}";
                plain.Append(hidden);
                markup.Append($"[{Theme.Muted}]{hidden}[/]");
                break;
            }

            if (index == _selectedAttachment)
            {
                cursor = plain.Length + separator.Length;
            }

            var color = index == _selectedAttachment ? Theme.Selected : _attachments[index].Color;
            label = TextWidth.Truncate(label, Math.Max(1, available - overflow.Length));
            plain.Append(separator).Append(label);
            markup.Append(separator).Append($"[{color}]{MarkupText.Escape(label)}[/]");
        }

        return (new PaintLine(markup.ToString(), plain.ToString()).Fit(width), cursor);
    }
}
