using System.Text;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>
/// Detects the document formats every file-capable adapter accepts: PDF and
/// UTF-8 plain text. A text file has no signature, so it is accepted only when
/// it is valid UTF-8 without control bytes other than whitespace.
/// </summary>
internal static class DocumentFormat
{
    public static string? DetectMimeType(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith("%PDF-"u8))
        {
            return "application/pdf";
        }

        return IsPlainText(data) ? "text/plain" : null;
    }

    private static bool IsPlainText(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf]))
        {
            data = data[3..];
        }

        foreach (var value in data)
        {
            if (value < 0x20 && value is not (0x09 or 0x0a or 0x0d or 0x0c))
            {
                return false;
            }

            if (value == 0x7f)
            {
                return false;
            }
        }

        try
        {
            _ = new UTF8Encoding(false, true).GetCharCount(data);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
