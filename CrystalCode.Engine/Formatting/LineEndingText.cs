namespace CrystalCode.Engine.Formatting;

/// <summary>Detects and applies the dominant line ending of a text.</summary>
internal static class LineEndingText
{
    /// <summary>
    /// True for CRLF, false for LF, null when the text has no line break.
    /// A text with more CRLF breaks than bare LF breaks is CRLF.
    /// </summary>
    public static bool? IsCrLf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var crlf = 0;
        var lf = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '\n')
            {
                continue;
            }

            if (index > 0 && text[index - 1] == '\r')
            {
                crlf++;
            }
            else
            {
                lf++;
            }
        }

        return crlf + lf == 0 ? null : crlf > lf;
    }

    public static string Apply(string text, bool crlf)
    {
        ArgumentNullException.ThrowIfNull(text);
        var unified = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return crlf ? unified.Replace("\n", "\r\n", StringComparison.Ordinal) : unified;
    }
}
