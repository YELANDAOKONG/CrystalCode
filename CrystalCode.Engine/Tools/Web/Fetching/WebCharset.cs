using System.Text;

namespace CrystalCode.Engine.Tools.Web.Fetching;

/// <summary>
/// Decodes a response body with the charset its <c>Content-Type</c> names, or
/// UTF-8 when it names none or one this runtime does not know. A byte order
/// mark wins over the header.
/// </summary>
internal static class WebCharset
{
    // GBK, Shift_JIS, and the Windows code pages are not built in. The provider
    // ships with the runtime; registering it adds no package.
    static WebCharset() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string Decode(byte[] bytes, string? charset)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var encoding = Resolve(charset);
        using var stream = new MemoryStream(bytes);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static Encoding Resolve(string? charset)
    {
        if (string.IsNullOrWhiteSpace(charset))
        {
            return Encoding.UTF8;
        }

        try
        {
            return Encoding.GetEncoding(charset.Trim('"', '\'', ' '));
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8;
        }
    }
}
