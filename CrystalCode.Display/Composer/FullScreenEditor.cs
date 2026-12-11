using CrystalCode.Display.Input;
using CrystalCode.Display.Input.Interfaces;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;

namespace CrystalCode.Display.Composer;

/// <summary>
/// Full-screen editor for a long prompt. It owns an isolated buffer, so the
/// composer draft changes only when the editor is applied.
/// </summary>
public sealed class FullScreenEditor
{
    // Left and right border plus one space of padding inside each.
    private const int SideColumns = 2;
    private const int BorderColumns = SideColumns * 2;

    private readonly ComposerBuffer _buffer = new()
    {
        ShowPrompt = false,
        Placeholder = "Type or paste your prompt here."
    };

    private int _bodyRows = 1;

    public FullScreenEditor(ComposerDraft draft, bool planMode, string? customMode)
    {
        ArgumentNullException.ThrowIfNull(draft);
        _buffer.PlanMode = planMode;
        _buffer.CustomMode = customMode;
        _buffer.Replace(draft);
    }

    public bool Closed { get; private set; }

    /// <summary>True when the editor closed through apply rather than cancel.</summary>
    public bool Applied { get; private set; }

    public ComposerDraft Draft => _buffer.Draft;

    public void InsertAttachment(string kind, int number) => _buffer.InsertAttachment(kind, number);

    public void ForgetAttachments() => _buffer.ForgetAttachments();

    public bool PasteRequested { get; private set; }

    public void Handle(IInputEvent item)
    {
        PasteRequested = false;
        switch (item)
        {
            case InputKey { Key: ConsoleKey.Escape }:
                Closed = true;
                break;
            case InputKey { Key: ConsoleKey.F8, Modifiers: ConsoleModifiers.None }:
            case InputKey { Key: ConsoleKey.S, Modifiers: ConsoleModifiers.Control }:
                Applied = true;
                Closed = true;
                break;
            case InputPaste paste:
                _buffer.Insert(paste.Text);
                break;
            case InputWheel wheel:
                // Positive delta is toward the start of the text.
                MoveRows(wheel.Delta);
                break;
            case InputKey { Key: ConsoleKey.PageUp }:
                MoveRows(PageRows());
                break;
            case InputKey { Key: ConsoleKey.PageDown }:
                MoveRows(-PageRows());
                break;
            case InputKey key:
                HandleKey(key);
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Paints a bordered frame. Every row is built to exactly <paramref name="width"/>
    /// columns with the side borders at fixed columns, so scrolling the text
    /// window never moves or breaks the border. The last columns, outside the
    /// border, hold a gap and the scrollbar; they are always reserved so the
    /// text wraps the same whether or not the bar shows.
    /// </summary>
    public ComposerView Paint(int width, int height)
    {
        var barColumns = width - TranscriptScrollbar.Columns > BorderColumns ? TranscriptScrollbar.Columns : 0;
        var frame = width - barColumns;
        var inner = Math.Max(1, frame - BorderColumns);
        var bodyRows = Math.Max(1, height - 2);
        var attachmentRows = _buffer.AttachmentCount > 0 && bodyRows > 1 ? 1 : 0;
        _bodyRows = bodyRows - attachmentRows;
        // Project reserves one column for the cursor at the right edge.
        var body = _buffer.Project(inner + 1, bodyRows);
        var thumb = barColumns == 0
            ? null
            : TranscriptScrollbar.ThumbFromTop(body.TotalRows - attachmentRows, _bodyRows, body.FirstRow);
        var lines = new List<PaintLine>(height)
        {
            WithBar(TopBorder(frame), barColumns, null)
        };
        for (var row = 0; row < bodyRows; row++)
        {
            var content = row < body.Lines.Count ? body.Lines[row] : PaintLine.Blank;
            PaintLine? bar = row < attachmentRows ? null : TranscriptScrollbar.Cell(row - attachmentRows, thumb);
            lines.Add(WithBar(Side(content, inner), barColumns, bar));
        }

        lines.Add(WithBar(BottomBorder(frame), barColumns, null));
        return new ComposerView(lines, body.CursorRow + 1, body.CursorColumn + SideColumns);
    }

    private static PaintLine WithBar(PaintLine line, int barColumns, PaintLine? cell)
    {
        if (barColumns == 0)
        {
            return line;
        }

        var gap = new string(' ', barColumns - 1);
        var bar = cell ?? new PaintLine(" ", " ");
        return new PaintLine(line.Markup + gap + bar.Markup, line.Plain + gap + bar.Plain);
    }

    private static PaintLine Side(PaintLine content, int inner)
    {
        var fitted = content.Fit(inner);
        var padding = new string(' ', Math.Max(0, inner - TextWidth.Measure(fitted.Plain)));
        var markup = Border("\u2502 ") + fitted.Markup + padding + Border(" \u2502");
        return new PaintLine(markup, "\u2502 " + fitted.Plain + padding + " \u2502");
    }

    private PaintLine TopBorder(int width)
    {
        var title = TextWidth.Truncate(Title(), Math.Max(0, width - 6));
        return Rule("\u256d", "\u256e", title, width);
    }

    private static PaintLine BottomBorder(int width)
    {
        var hints = TextWidth.Truncate("F8 or Ctrl+S: apply   Esc: cancel", Math.Max(0, width - 6));
        return Rule("\u2570", "\u256f", hints, width);
    }

    private static PaintLine Rule(string left, string right, string label, int width)
    {
        var text = label.Length == 0 ? string.Empty : " " + label + " ";
        var dashes = Math.Max(0, width - 2 - 1 - TextWidth.Measure(text));
        var plain = left + "\u2500" + text + new string('\u2500', dashes) + right;
        return new PaintLine(Border(plain), plain);
    }

    private static string Border(string text) =>
        $"[{Theme.Chrome}]{MarkupText.Escape(text)}[/]";

    private int PageRows() => Math.Max(1, _bodyRows - 1);

    /// <summary>
    /// Moves the cursor by visual rows; the window follows the cursor. A
    /// positive count moves toward the start. The buffer has no history here,
    /// so reaching either end stops.
    /// </summary>
    private void MoveRows(int towardStart)
    {
        var key = towardStart > 0 ? ConsoleKey.UpArrow : ConsoleKey.DownArrow;
        var input = new InputKey(key, '\0', ConsoleModifiers.None);
        for (var step = Math.Abs(towardStart); step > 0; step--)
        {
            var before = _buffer.Cursor;
            _buffer.Handle(input);
            if (_buffer.Cursor == before)
            {
                break;
            }
        }
    }

    private void HandleKey(InputKey key)
    {
        // Enter, Tab, and ? mean submit, mode cycle, and help in the composer.
        // Here they are text.
        if (key.Key == ConsoleKey.Enter || key.KeyChar == '\r')
        {
            _buffer.Insert("\n");
            return;
        }

        if (key.Key == ConsoleKey.Tab || key.KeyChar == '\t')
        {
            if (!key.Modifiers.HasFlag(ConsoleModifiers.Shift))
            {
                _buffer.Insert("\t");
            }

            return;
        }

        if (key.KeyChar == '?')
        {
            _buffer.Insert("?");
            return;
        }

        PasteRequested = _buffer.Handle(key) == ComposerAction.PasteAttachment;
    }

    private string ModeName() =>
        !string.IsNullOrEmpty(_buffer.CustomMode) ? _buffer.CustomMode
        : _buffer.PlanMode ? "Plan"
        : "Work";

    private string Title()
    {
        var text = _buffer.Text;
        var line = 1;
        var total = 1;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\n')
            {
                continue;
            }

            total++;
            if (index < _buffer.Cursor)
            {
                line++;
            }
        }

        return $"{ModeName()}   Line {line}/{total}";
    }
}
