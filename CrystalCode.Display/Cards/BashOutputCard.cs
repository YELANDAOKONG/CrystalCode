using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;

namespace CrystalCode.Display.Cards;

/// <summary>Only captured output belongs inside the border. The right edge tracks the visible log window.</summary>
internal static class BashOutputCard
{
    internal const int HorizontalInset = 4;
    internal const int BorderRows = 2;
    private const int ActivityWidth = 12;
    private const int PulseWidth = 3;

    internal static string Activity(long tick)
    {
        const int travel = ActivityWidth - PulseWidth;
        var start = Math.Abs((int)(tick % (2 * travel)) - travel);
        return new string('─', start) + new string('━', PulseWidth) + new string('─', travel - start);
    }

    internal static IEnumerable<PaintLine> Paint(
        IReadOnlyList<string> lines, int first, int rows, int width, string heading, bool expired)
    {
        var title = $" {heading} ";
        var caption = expired ? " Earlier Output Expired " : "";
        var label = PaintLine.Colored(Theme.Accent, title);
        var corner = PaintLine.Colored(Theme.Rule, "╭─");
        var rule = PaintLine.Colored(Theme.Rule, new string('─', width - title.Length - 3) + "╮");
        yield return new PaintLine(corner.Markup + label.Markup + rule.Markup, corner.Plain + label.Plain + rule.Plain);
        var thumb = TranscriptScrollbar.ThumbFromTop(lines.Count, rows, first);
        var left = PaintLine.Colored(Theme.Rule, "│ ");
        var body = width - HorizontalInset;
        for (var row = 0; row < rows; row++)
        {
            var value = first + row < lines.Count ? lines[first + row] : "";
            var content = PaintLine.Colored(Theme.Chrome, value).Fit(body);
            var padding = new string(' ', body - TextWidth.Measure(content.Plain) + 1);
            var right = thumb.HasValue ? TranscriptScrollbar.Cell(row, thumb) : PaintLine.Colored(Theme.Rule, "│");
            yield return new PaintLine(left.Markup + content.Markup + padding + right.Markup,
                left.Plain + content.Plain + padding + right.Plain);
        }
        yield return PaintLine.Colored(Theme.Rule, "╰─" + caption + new string('─', width - caption.Length - 3) + "╯");
    }
}
