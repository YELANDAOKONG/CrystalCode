namespace CrystalCode.Engine.Tools.Resources;

/// <summary>Detects supported image formats by their file signatures.</summary>
internal static class ImageFormat
{
    public const string SupportedFormats = "PNG, JPEG, GIF, or WebP image";

    public static string? DetectMimeType(ReadOnlySpan<byte> data)
    {
        ReadOnlySpan<byte> png =
            [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        if (data.StartsWith(png))
        {
            return "image/png";
        }

        ReadOnlySpan<byte> jpeg = [0xff, 0xd8, 0xff];
        if (data.StartsWith(jpeg))
        {
            return "image/jpeg";
        }

        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }

        if (data.Length >= 12
            && data[..4].SequenceEqual("RIFF"u8)
            && data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }

        return null;
    }
}
