using System.Text;
using CrystalCode.Display.Paint;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace CrystalCode.Display.Shell;

/// <summary>
/// One frame row as styled segments that are already cropped to the terminal
/// width. Spectre wraps markup that it measures as wider than the console and
/// writes a line feed, which would shift every row below it. A row built here
/// is never re-wrapped: if a width estimate is off, the tail is cropped.
/// </summary>
internal sealed class FrameRow : IRenderable
{
    private const int RasterWidth = 4096;

    private readonly IReadOnlyList<Segment> _segments;

    private FrameRow(IReadOnlyList<Segment> segments)
    {
        _segments = segments;
    }

    public bool IsEmpty => _segments.Count == 0;

    /// <summary>
    /// Markup that is safe to hand to Spectre: tabs expanded and every control
    /// character removed.
    /// </summary>
    public static string SafeMarkup(PaintLine line)
    {
        var markup = line.Markup ?? string.Empty;
        if (markup.Length == 0)
        {
            return markup;
        }

        if (markup.Contains('\t'))
        {
            markup = TextWidth.ExpandTabs(markup);
        }

        return TerminalText.StripControls(markup);
    }

    public static FrameRow Create(PaintLine line, int width, IAnsiConsole raster, Color? background = null)
    {
        ArgumentNullException.ThrowIfNull(raster);
        var markup = SafeMarkup(line);
        if (width < 1 || (markup.Length == 0 && (background is null || background == Color.Default)))
        {
            return new FrameRow([]);
        }

        var segments = new List<Segment>();
        var used = 0;
        foreach (var segment in new Markup(markup).GetSegments(raster))
        {
            if (segment.IsLineBreak || segment.IsControlCode)
            {
                continue;
            }

            var cells = segment.CellCount();
            if (used + cells <= width)
            {
                segments.Add(segment);
                used += cells;
                continue;
            }

            var cropped = Crop(segment, width - used);
            if (cropped is not null)
            {
                segments.Add(cropped);
                used += cropped.CellCount();
            }

            break;
        }

        var color = background ?? Color.Default;
        if (color != Color.Default || Theme.TransparencyMarker is not null)
        {
            var fill = new Style(background: color);
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (Theme.TransparencyMarker is { } marker && segment.Style.Background == marker)
                {
                    var style = new Style(segment.Style.Foreground, Color.Default, segment.Style.Decoration);
                    segments[index] = new Segment(segment.Text, style);
                }
                else if (segment.Style.Background == Color.Default)
                {
                    segments[index] = new Segment(segment.Text, fill.Combine(segment.Style));
                }
            }

            if (color != Color.Default && used < width)
            {
                segments.Add(new Segment(new string(' ', width - used), fill));
            }
        }

        return new FrameRow(segments);
    }

    public static IAnsiConsole CreateRaster() => WidgetPaint.CreateConsole(RasterWidth);

    /// <summary>Total terminal cells of the row as Spectre counts them.</summary>
    public int CellCount()
    {
        var total = 0;
        foreach (var segment in _segments)
        {
            total += segment.CellCount();
        }

        return total;
    }

    public Measurement Measure(RenderOptions options, int maxWidth) =>
        new(0, maxWidth);

    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth) => _segments;

    private static Segment? Crop(Segment segment, int budget)
    {
        if (budget < 1)
        {
            return null;
        }

        var builder = new StringBuilder();
        var used = 0;
        foreach (var rune in segment.Text.EnumerateRunes())
        {
            var text = rune.ToString();
            var cells = new Segment(text).CellCount();
            if (used + cells > budget)
            {
                break;
            }

            builder.Append(text);
            used += cells;
        }

        return builder.Length == 0 ? null : new Segment(builder.ToString(), segment.Style);
    }
}
