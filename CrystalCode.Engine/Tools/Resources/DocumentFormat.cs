using System.Text;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>Detects PDF and UTF-8 plain text without disallowed controls.</summary>
internal static class DocumentFormat
{
    private const int BufferBytes = 8192;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static bool IsPdf(ReadOnlySpan<byte> data) => data.StartsWith("%PDF-"u8);

    public static string? DetectMimeType(ReadOnlySpan<byte> data)
    {
        if (IsPdf(data))
        {
            return "application/pdf";
        }

        if (ContainsControlBytes(data))
        {
            return null;
        }

        try
        {
            _ = StrictUtf8.GetCharCount(data);
            return "text/plain";
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public static async Task<bool> IsPlainTextAsync(Stream source, CancellationToken cancellationToken)
    {
        var bytes = new byte[BufferBytes];
        var characters = new char[StrictUtf8.GetMaxCharCount(BufferBytes)];
        var decoder = StrictUtf8.GetDecoder();
        try
        {
            while (true)
            {
                var count = await source.ReadAsync(bytes, cancellationToken);
                if (ContainsControlBytes(bytes.AsSpan(0, count)))
                {
                    return false;
                }

                _ = decoder.GetChars(bytes.AsSpan(0, count), characters, flush: count == 0);
                if (count == 0)
                {
                    return true;
                }
            }
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool ContainsControlBytes(ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
        {
            if ((value < 0x20 && value is not (0x09 or 0x0a or 0x0d or 0x0c)) || value == 0x7f)
            {
                return true;
            }
        }

        return false;
    }
}
