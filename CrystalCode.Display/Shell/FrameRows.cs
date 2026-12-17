using CrystalCode.Display.Composer;
using CrystalCode.Display.Paint;

namespace CrystalCode.Display.Shell;

/// <summary>
/// Builds one full-height frame and names the rows that changed.
/// </summary>
public static class FrameRows
{
    public static IReadOnlyList<PaintLine> Assemble(
        ShellRegions regions,
        IReadOnlyList<PaintLine> transcript,
        IReadOnlyList<PaintLine> overlay,
        PaintLine status,
        IReadOnlyList<PaintLine> queue,
        ComposerView composer,
        PaintLine? progress = null,
        IReadOnlyList<PaintLine>? todos = null)
    {
        ArgumentNullException.ThrowIfNull(transcript);
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(composer);
        todos ??= [];
        var lines = new PaintLine[regions.Height];
        var row = 0;
        row = CopyBlock(lines, transcript, regions.TranscriptRows, regions.Width, row, regions.Height);
        if (regions.SidebarWidth > 0)
        {
            var joint = regions.Width - regions.SidebarWidth + 1;
            lines[row++] = PaintLine.Colored(Theme.Rule, new string('─', joint) + "┴" + new string('─', regions.Width - joint - 1));
        }
        row = CopyBlock(lines, overlay, regions.OverlayRows, regions.Width, row, regions.Height);
        row = CopyBlock(lines, todos, regions.TodoRows, regions.Width, row, regions.Height);
        if (regions.ProgressRows > 0)
        {
            if (row >= 0 && row < regions.Height)
            {
                lines[row] = (progress ?? PaintLine.Blank).Fit(regions.Width);
            }

            row++;
        }

        if (row >= 0 && row < regions.Height)
        {
            lines[row] = status.Fit(regions.Width).WithBackground(Theme.StatusBg, regions.Width);
        }

        row++;
        row = CopyBlock(lines, queue, regions.QueueRows, regions.Width, row, regions.Height);
        CopyBlock(lines, composer.Lines, regions.ComposerRows, regions.Width, row, regions.Height, Theme.ComposerBg);
        return lines;
    }

    public static IReadOnlyList<PaintLine> Notice(int width, int height, string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var rows = Math.Max(1, height);
        var frame = new PaintLine[rows];
        Array.Fill(frame, PaintLine.Blank);
        var columns = Math.Max(0, width);
        if (columns < 1)
        {
            return frame;
        }

        var truncated = TextWidth.Measure(message) <= columns
            ? message
            : TextWidth.Truncate(message, columns);
        var padding = Math.Max(0, (columns - TextWidth.Measure(truncated)) / 2);
        frame[(rows - 1) / 2] = PaintLine.Colored(Theme.Fail, new string(' ', padding) + truncated);
        return frame;
    }

    public static IReadOnlyList<int> Dirty(
        IReadOnlyList<PaintLine>? previous,
        IReadOnlyList<PaintLine> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (previous is null || previous.Count != current.Count)
        {
            var all = new int[current.Count];
            for (var i = 0; i < all.Length; i++)
            {
                all[i] = i;
            }

            return all;
        }

        var dirty = new List<int>();
        for (var i = 0; i < current.Count; i++)
        {
            if (previous[i] != current[i])
            {
                dirty.Add(i);
            }
        }

        return dirty;
    }

    private static int CopyBlock(
        PaintLine[] lines,
        IReadOnlyList<PaintLine> source,
        int rows,
        int width,
        int row,
        int height,
        string? background = null)
    {
        for (var i = 0; i < rows; i++)
        {
            if (row >= 0 && row < height)
            {
                var line = i < source.Count ? source[i] : PaintLine.Blank;
                var fitted = line.Fit(width);
                lines[row] = background is null ? fitted : fitted.WithBackground(background, width);
            }

            row++;
        }

        return row;
    }
}
