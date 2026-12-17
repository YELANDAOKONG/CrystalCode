using CrystalCode.Display.Composer;
using CrystalCode.Display.Paint;
using Spectre.Console;

namespace CrystalCode.Display.Shell;

/// <summary>
/// Paints one retained frame. Unchanged rows stay; a size change clears.
/// Owns cursor placement, not Live.
/// </summary>
public sealed class ScreenPainter
{
    private const string BeginSynchronizedUpdate = "\u001b[?2026h";
    private const string EndSynchronizedUpdate = "\u001b[?2026l";
    private Color _background = Color.Default;
    private PaintLine[]? _previous;
    private IAnsiConsole? _raster;

    public void Clear()
    {
        _previous = null;
    }

    public void Paint(
        ShellRegions regions,
        IReadOnlyList<PaintLine> transcript,
        IReadOnlyList<PaintLine> overlay,
        PaintLine status,
        IReadOnlyList<PaintLine> queue,
        ComposerView composer,
        bool resetFrame = false,
        PaintLine? progress = null,
        IReadOnlyList<PaintLine>? todos = null,
        bool showCursor = true)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(composer);
        var frame = FrameRows.Assemble(
            regions,
            transcript,
            overlay,
            status,
            queue,
            composer,
            progress,
            todos);
        // One synchronized update per frame, so a terminal that supports mode
        // 2026 presents rows and cursor together. Others ignore the mode.
        AnsiConsole.Write(new ControlCode(BeginSynchronizedUpdate));
        try
        {
            WriteFrame(frame, regions.Width, regions.Height, resetFrame);
            if (showCursor)
            {
                var cursorLine = Math.Clamp(
                    regions.ComposerTop + composer.CursorRow + 1,
                    1,
                    regions.Height);
                var cursorColumn = Math.Clamp(composer.CursorColumn + 1, 1, regions.Width);
                AnsiConsole.Cursor.SetPosition(cursorColumn, cursorLine);
                AnsiConsole.Cursor.Show();
            }
            else
            {
                AnsiConsole.Cursor.Hide();
            }
        }
        finally
        {
            AnsiConsole.Write(new ControlCode(EndSynchronizedUpdate));
        }

        _previous = [.. frame];
    }

    /// <summary>
    /// Paints a full-screen frame. The cursor stays hidden unless a zero-based
    /// row and column are given.
    /// </summary>
    public void PaintFrame(
        IReadOnlyList<PaintLine> frame,
        int width,
        int height,
        bool resetFrame,
        (int Row, int Column)? cursor = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        AnsiConsole.Write(new ControlCode(BeginSynchronizedUpdate));
        try
        {
            WriteFrame(frame, width, height, resetFrame);
            if (cursor is { } position)
            {
                AnsiConsole.Cursor.SetPosition(
                    Math.Clamp(position.Column + 1, 1, width),
                    Math.Clamp(position.Row + 1, 1, height));
                AnsiConsole.Cursor.Show();
            }
            else
            {
                AnsiConsole.Cursor.Hide();
            }
        }
        finally
        {
            AnsiConsole.Write(new ControlCode(EndSynchronizedUpdate));
        }

        _previous = [.. frame];
    }

    private void WriteFrame(IReadOnlyList<PaintLine> frame, int width, int height, bool resetFrame)
    {
        var background = Style.Parse(Theme.Background).Foreground;
        var rewriteAll = background != _background || resetFrame || _previous is null || _previous.Length != frame.Count;
        _background = background;
        var dirty = rewriteAll ? null : FrameRows.Dirty(_previous, frame);
        AnsiConsole.Cursor.Hide();
        if (rewriteAll)
        {
            AnsiConsole.Write(new ControlCode("\u001b[2J\u001b[H"));
        }

        // Wrap-off plus absolute rows: a full-width write must not scroll the frame.
        AnsiConsole.Write(new ControlCode("\u001b[?7l"));
        try
        {
            if (rewriteAll)
            {
                for (var row = 0; row < frame.Count; row++)
                {
                    WriteLine(frame[row], row, height, width);
                }
            }
            else
            {
                foreach (var row in dirty!)
                {
                    WriteLine(frame[row], row, height, width);
                }
            }
        }
        finally
        {
            // A row that fills the width leaves the pending-wrap flag set.
            // Turning autowrap back on in that state inserts a line and
            // shifts ASCII onto the rows below, which are not redrawn until
            // their text changes. Park the cursor while autowrap is still off.
            AnsiConsole.Write(new ControlCode("\u001b[1;1H\u001b[?7h"));
        }
    }

    private void WriteLine(PaintLine line, int row, int height, int width)
    {
        if (row < 0 || row >= height)
        {
            return;
        }

        AnsiConsole.Write(new ControlCode($"\u001b[{row + 1};1H\u001b[2K"));
        var rendered = FrameRow.Create(line, width, _raster ??= FrameRow.CreateRaster(), _background);
        if (!rendered.IsEmpty)
        {
            AnsiConsole.Write(rendered);
        }
    }
}
