using System.Text;

using CrystalCode.Engine.Sessions.Transcripts;
using CrystalCode.Engine.Tools;

namespace CrystalCode.Engine.Sessions;

/// <summary>Plain-text form of a <see cref="TranscriptDocument"/>, for front ends that do not draw cards.</summary>
internal static class PluginDocumentText
{
    public static string Format(TranscriptDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = new StringBuilder();
        ToolOutputText.AppendLine(text, document.Title);
        foreach (var block in document.Blocks)
        {
            text.Append(ToolOutputText.LineSeparator);
            Append(text, block);
        }

        return text.ToString().TrimEnd();
    }

    private static void Append(StringBuilder text, TranscriptDocumentBlock block)
    {
        switch (block.Kind)
        {
            case "paragraph":
                foreach (var line in block.Lines)
                {
                    ToolOutputText.AppendLine(text, line);
                }

                break;
            case "list":
                foreach (var line in block.Lines)
                {
                    text.Append("- ");
                    ToolOutputText.AppendLine(text, line);
                }

                break;
            case "keyValues":
                var keyWidth = block.Rows.Count == 0 ? 0 : block.Rows.Max(static row => row[0].Length);
                foreach (var row in block.Rows)
                {
                    text.Append(row[0].PadRight(keyWidth)).Append("  ");
                    ToolOutputText.AppendLine(text, row[1]);
                }

                break;
            case "table":
                var widths = block.Columns.Select((column, index) =>
                    Math.Max(column.Length, block.Rows.Count == 0 ? 0 : block.Rows.Max(row => row[index].Length))).ToArray();
                Row(text, block.Columns, widths);
                Row(text, widths.Select(static width => new string('-', width)).ToArray(), widths);
                foreach (var row in block.Rows)
                {
                    Row(text, row, widths);
                }

                break;
            default:
                break;
        }

        if (block.Omitted > 0)
        {
            ToolOutputText.AppendLine(text, $"({block.Omitted} more omitted)");
        }
    }

    private static void Row(StringBuilder text, IReadOnlyList<string> cells, int[] widths) =>
        ToolOutputText.AppendLine(
            text,
            string.Join("  ", cells.Select((cell, index) => cell.PadRight(widths[index]))).TrimEnd());
}
