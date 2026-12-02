namespace CrystalCode.Engine.Tools.Videos;

/// <summary>Loads a supported local video file as bytes without decoding it.</summary>
internal static class VideoFile
{
    public const int MaximumBytes = 20 * 1024 * 1024;

    public static VideoData Load(string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.SequentialScan);
        if (stream.Length == 0)
        {
            throw new InvalidDataException("The video file is empty.");
        }

        if (stream.Length > MaximumBytes)
        {
            throw new InvalidDataException("The video file exceeds the 20 MiB host limit.");
        }

        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        var mimeType = DetectMimeType(data)
            ?? throw new InvalidDataException(
                "The file is not a supported MP4, MOV, WebM, AVI, FLV, MPEG, WMV, or 3GPP video.");
        return new VideoData(mimeType, data);
    }

    public static string? DetectMimeType(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 12 && data.Slice(4, 4).SequenceEqual("ftyp"u8))
        {
            var brand = data.Slice(8, 4);
            if (brand.SequenceEqual("qt  "u8))
            {
                return "video/mov";
            }

            return brand.StartsWith("3gp"u8) ? "video/3gpp" : "video/mp4";
        }

        ReadOnlySpan<byte> ebml = [0x1a, 0x45, 0xdf, 0xa3];
        if (data.StartsWith(ebml))
        {
            // Matroska shares the EBML header; only the WebM doctype is accepted.
            return data[..Math.Min(data.Length, 64)].IndexOf("webm"u8) >= 0 ? "video/webm" : null;
        }

        if (data.Length >= 12
            && data[..4].SequenceEqual("RIFF"u8)
            && data.Slice(8, 4).SequenceEqual("AVI "u8))
        {
            return "video/avi";
        }

        if (data.StartsWith("FLV"u8))
        {
            return "video/x-flv";
        }

        ReadOnlySpan<byte> asf = [0x30, 0x26, 0xb2, 0x75, 0x8e, 0x66, 0xcf, 0x11];
        if (data.StartsWith(asf))
        {
            return "video/wmv";
        }

        ReadOnlySpan<byte> packHeader = [0x00, 0x00, 0x01, 0xba];
        ReadOnlySpan<byte> sequenceHeader = [0x00, 0x00, 0x01, 0xb3];
        return data.StartsWith(packHeader) || data.StartsWith(sequenceHeader) ? "video/mpeg" : null;
    }
}
