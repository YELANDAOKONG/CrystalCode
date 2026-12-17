using System.Text;
using CrystalCode.Display.Paint;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace CrystalCode.Display.Transcript;

/// <summary>
/// Shared rounded panel for user, thinking, tool, result, and summary blocks.
/// </summary>
public static class TranscriptCard
{
    public static IRenderable? TryCreate(TranscriptKind kind, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return null;
        }

        var header = Header(kind);
        if (header is null)
        {
            return null;
        }

        var content = RenderContent(kind, text);
        var borderStyle = BorderColor(kind);
        var panel = new Panel(content)
        {
            Header = new PanelHeader(header),
            Border = BoxBorder.Rounded,
            BorderStyle = Style.Parse(borderStyle),
            Padding = new Padding(1, 0, 1, 0),
            Expand = true
        };
        return new Padder(panel, new Padding(2, 0, 0, 0));
    }

    private static IRenderable RenderContent(TranscriptKind kind, string text)
    {
        if (kind != TranscriptKind.Result)
        {
            return new Markup($"[{Color(kind)}]{MarkupText.Escape(text)}[/]");
        }

        var sb = new StringBuilder();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var index = 0;
        while (index < lines.Length)
        {
            var line = lines[index];
            if (IsRemoved(line) || IsAdded(line))
            {
                // A run of removed lines then added lines is one hunk: paired lines mark their changed words.
                var removed = new List<string>();
                while (index < lines.Length && IsRemoved(lines[index]))
                {
                    removed.Add(lines[index++][1..]);
                }

                var added = new List<string>();
                while (index < lines.Length && IsAdded(lines[index]))
                {
                    added.Add(lines[index++][1..]);
                }

                foreach (var diff in DiffLines.Hunk(removed, added))
                {
                    sb.Append(diff.Markup).Append('\n');
                }

                continue;
            }

            if (TryTodoColor(line, out var todoColor))
            {
                sb.Append('[').Append(todoColor).Append(']').Append(MarkupText.Escape(line)).Append("[/]");
            }
            else if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                sb.Append('[').Append(Theme.Accent).Append(']').Append(MarkupText.Escape(line)).Append("[/]");
            }
            else if (line.StartsWith("... (", StringComparison.Ordinal))
            {
                sb.Append('[').Append(Theme.Muted).Append(']').Append(MarkupText.Escape(line)).Append("[/]");
            }
            else
            {
                sb.Append('[').Append(Theme.Ok).Append(']').Append(MarkupText.Escape(line)).Append("[/]");
            }

            sb.Append('\n');
            index++;
        }

        if (sb.Length > 0)
        {
            sb.Length--;
        }

        return new Markup(sb.ToString());
    }

    private static bool IsAdded(string line) =>
        line.StartsWith('+') && !line.StartsWith("+++", StringComparison.Ordinal);

    private static bool IsRemoved(string line) =>
        line.StartsWith('-') && !line.StartsWith("---", StringComparison.Ordinal)
        && !TryTodoColor(line, out _);

    private static bool TryTodoColor(string line, out string color)
    {
        color = Theme.Ok;
        if (line.Length < 6
            || !line.StartsWith("- [", StringComparison.Ordinal)
            || line[4] != ']')
        {
            return false;
        }

        var mapped = TodoMarks.Color(line[3]);
        if (mapped is null)
        {
            return false;
        }

        color = mapped;
        return true;
    }

    internal static string? Header(TranscriptKind kind) =>
        kind switch
        {
            TranscriptKind.User => "You",
            TranscriptKind.Thinking => "Thinking",
            TranscriptKind.Tool => "Tool",
            TranscriptKind.Result => "Result",
            TranscriptKind.Error => "Error",
            TranscriptKind.Summary => "Earlier context",
            _ => null
        };

    internal static string Color(TranscriptKind kind) =>
        kind switch
        {
            TranscriptKind.User => Theme.User,
            TranscriptKind.Thinking => Theme.Thinking,
            TranscriptKind.Tool => Theme.Tool,
            TranscriptKind.Result => Theme.Ok,
            TranscriptKind.Error => Theme.Fail,
            TranscriptKind.Summary => Theme.User,
            _ => Theme.Chrome
        };

    internal static string Background(TranscriptKind kind) => kind switch
    {
        TranscriptKind.User => Theme.Semantic("userBg", Theme.CardBg),
        TranscriptKind.Thinking => Theme.Semantic("thinkingBg", Theme.CardBg),
        TranscriptKind.Tool => Theme.Semantic("toolBg", Theme.CardBg),
        TranscriptKind.Result => Theme.Semantic("resultBg", Theme.CardBg),
        TranscriptKind.Error => Theme.Semantic("errorBg", Theme.CardBg),
        TranscriptKind.Approval => Theme.Semantic("approvalBg", Theme.CardBg),
        _ => Theme.CardBg
    };

    internal static string BorderColor(TranscriptKind kind) =>
        kind switch
        {
            TranscriptKind.User => Theme.Semantic("userBorder", Theme.Chrome),
            TranscriptKind.Thinking => Theme.Semantic("thinkingBorder", Theme.Rule),
            TranscriptKind.Tool => Theme.Semantic("toolBorder", Theme.Chrome),
            TranscriptKind.Result => Theme.Semantic("resultBorder", Theme.Rule),
            TranscriptKind.Error => Theme.Semantic("errorBorder", Theme.Fail),
            TranscriptKind.Summary => Theme.Chrome,
            _ => Theme.Chrome
        };
}
