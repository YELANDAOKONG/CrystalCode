using Spectre.Console;
using Spectre.Console.Rendering;

using CrystalCode.Display.Paint;

namespace CrystalCode.Run;

/// <summary>Formats the unattended trace with built-in styles and a fixed output width.</summary>
internal sealed class RunRichText
{
    private const int DefaultWidth = 80;
    private const int MinimumCardWidth = 12;

    private readonly TextWriter _output;
    private readonly StringWriter _buffer = new();
    private readonly IAnsiConsole _console;
    private readonly bool _color;
    private readonly int _width;
    private readonly bool _showCards;

    public RunRichText(TextWriter output, bool color, int? width, bool showCards)
    {
        _output = output;
        _color = color;
        _width = width is > 0 ? width.Value : DefaultWidth;
        _showCards = showCards;
        _console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(_buffer),
            Ansi = color ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = color ? ColorSystemSupport.Standard : ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            // The GitHub Actions enricher can re-enable ANSI for the buffered renderer.
            Enrichment = new() { UseDefaultEnrichers = false }
        });
        _console.Profile.Width = _width;
    }

    public void WriteLabel(string label, string style)
    {
        var plain = TerminalText.SanitizeLine(label);
        if (_color)
        {
            Write(new Text(plain, Style.Parse(style)));
        }
        else
        {
            _output.WriteLine(plain);
        }
    }

    public void WriteMarkdown(string text)
    {
        foreach (var line in MarkdownRenderer.RenderBuiltIn(TerminalText.Sanitize(text), _width))
        {
            if (_color && line.Markup.Length > 0)
            {
                Write(new Markup(line.Markup));
            }
            else
            {
                _output.WriteLine(line.Plain);
            }
        }
    }

    public void WriteCard(string label, string body, string color)
    {
        var titleStyle = $"bold {color}";
        if (!_showCards || _width < MinimumCardWidth)
        {
            WriteLabel(label, titleStyle);
            if (body.Length > 0)
            {
                WriteLiteral(body);
            }

            return;
        }

        var title = new Text(TerminalText.SanitizeLine(label), Style.Parse(titleStyle));
        var content = new Text(TerminalText.Sanitize(body));
        var rows = new Rows(title, content);
        Write(new Panel(rows)
        {
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse(color),
            Padding = new Padding(1, 0, 1, 0)
        });
    }

    public void WriteLiteral(string text)
    {
        foreach (var line in TerminalText.Sanitize(text).Split('\n'))
        {
            _output.WriteLine(line.Length > 0 ? "  " + line : line);
        }
    }

    private void Write(IRenderable renderable)
    {
        _buffer.GetStringBuilder().Clear();
        _console.Write(renderable);
        using var reader = new StringReader(_buffer.ToString());
        while (reader.ReadLine() is { } line)
        {
            _output.WriteLine(line);
        }
    }
}
