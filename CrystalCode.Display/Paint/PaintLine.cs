namespace CrystalCode.Display.Paint;

/// <summary>
/// One screen row: Spectre markup plus the measured plain text.
/// Plain is the visual column text; padding uses this width, not markup tags.
/// </summary>
public readonly record struct PaintLine(string Markup, string Plain)
{
    public static PaintLine Blank { get; } = new(string.Empty, string.Empty);

    internal PaintLine WithBackground(string color, int width = 0, int margin = 0)
    {
        if (color.Equals(Theme.Bg, StringComparison.OrdinalIgnoreCase))
        {
            return this;
        }

        var pad = width > 0 ? new string(' ', Math.Max(0, width - TextWidth.Measure(Plain))) : string.Empty;
        var fill = Theme.PaintColor(color);
        return new PaintLine($"{Markup[..margin]}[on {fill}]{Markup[margin..]}{pad}[/]", Plain + pad);
    }

    internal PaintLine WithGutterMarker(int column, string marker, string style)
    {
        if (Plain.Length == 0)
        {
            return Colored(style, marker);
        }
        if (column >= Plain.Length || Plain[column] != ' ')
        {
            return this;
        }
        // Walk only the blank leading gutter. Skip style tags without rewriting body markup.
        var offset = 0;
        var spaces = 0;
        while (offset < Markup.Length)
        {
            if (Markup[offset] == '[')
            {
                var end = Markup.IndexOf(']', offset);
                if (end < 0)
                {
                    break;
                }
                offset = end + 1;
                continue;
            }
            if (Markup[offset] != ' ')
            {
                break;
            }
            if (spaces++ == column)
            {
                return new PaintLine(Markup.Remove(offset, 1).Insert(offset, $"[{style}]{marker}[/]"),
                    Plain.Remove(column, 1).Insert(column, marker));
            }
            offset++;
        }
        return this;
    }

    internal PaintLine Highlight(int left, int right)
    {
        var start = left == 0 ? 0 : TextWidth.FitEnd(Plain, 0, Plain.Length, left);
        var end = TextWidth.FitEnd(Plain, start, Plain.Length, right - left);
        var result = new System.Text.StringBuilder();
        var position = 0;
        var background = Theme.Semantic("selectionBg", string.Empty);
        var open = background.Length == 0 ? "[reverse]" : $"[on {Theme.PaintColor(background)}]";
        var active = false;
        for (var i = 0; i < Markup.Length;)
        {
            var escaped = Markup[i] is '[' or ']' && i + 1 < Markup.Length && Markup[i + 1] == Markup[i];
            var tag = Markup[i] == '[' && !escaped ? Markup.IndexOf(']', i) : -1;
            var highlight = tag < 0 && position >= start && position < end;
            if (active != highlight)
            {
                result.Append(highlight ? open : "[/]");
                active = highlight;
            }
            var next = tag >= 0 ? tag + 1 : i + (escaped ? 2 : 1);
            result.Append(Markup, i, next - i);
            if (tag < 0)
            {
                position++;
            }
            i = next;
        }
        if (active)
        {
            result.Append("[/]");
        }
        return new PaintLine(result.ToString(), Plain);
    }

    internal PaintLine Indent(int columns)
    {
        if (columns == 0)
        {
            return this;
        }
        var padding = new string(' ', columns);
        return new PaintLine(padding + Markup, padding + Plain);
    }

    public static PaintLine Colored(string color, string plain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(color);
        ArgumentNullException.ThrowIfNull(plain);
        if (TerminalText.HasControls(plain))
        {
            // SanitizeLine turns a tab into one space. A row keeps tabs so Fit
            // can expand them; breaks still become spaces, without carriage-return
            // overwrite.
            plain = plain.Contains('\t')
                ? FlattenBreaksKeepingTabs(plain)
                : TerminalText.SanitizeLine(plain);
        }

        return new PaintLine($"[{color}]{MarkupText.Escape(plain)}[/]", plain);
    }

    private static string FlattenBreaksKeepingTabs(string plain)
    {
        var parts = plain.Split('\t');
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = TerminalText.SanitizeLine(parts[i]);
        }

        return string.Join('\t', parts);
    }

    /// <summary>
    /// Fits the row to the width. A row never leaves here holding a control
    /// character: the markup and plain text are stripped as a backstop for any
    /// caller that built a row by hand.
    /// </summary>
    public PaintLine Fit(int width)
    {
        if (width < 1)
        {
            return Blank;
        }

        var line = Plain.Contains('\t') || Markup.Contains('\t')
            ? new PaintLine(
                TextWidth.ExpandTabs(Markup),
                TextWidth.ExpandTabs(Plain))
            : this;
        if (TerminalText.HasControls(line.Markup) || TerminalText.HasControls(line.Plain))
        {
            line = new PaintLine(
                TerminalText.StripControls(line.Markup),
                TerminalText.StripControls(line.Plain));
        }

        if (TextWidth.Measure(line.Plain) <= width)
        {
            return line;
        }

        return Colored(Theme.Chrome, TextWidth.Truncate(line.Plain, width));
    }
}
