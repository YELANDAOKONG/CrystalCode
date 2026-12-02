using Crystal.Media;
using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>
/// Loads a local audio, video, or document file as bytes without decoding it,
/// and wraps it as the Crystal content block the description model reads.
/// </summary>
internal static class ResourceFile
{
    public const int MaximumBytes = 20 * 1024 * 1024;

    public static ResourceData Load(ResourceKind kind, string fullPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fullPath);
        var word = ResourceKinds.Word(kind);
        using var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.SequentialScan);
        if (stream.Length == 0)
        {
            throw new InvalidDataException($"The {word} file is empty.");
        }

        if (stream.Length > MaximumBytes)
        {
            throw new InvalidDataException($"The {word} file exceeds the 20 MiB host limit.");
        }

        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        var mimeType = DetectMimeType(kind, data)
            ?? throw new InvalidDataException($"The file is not a supported {Formats(kind)}.");
        return new ResourceData(mimeType, data, Path.GetFileName(fullPath));
    }

    public static MultimodalContent ToContent(ResourceKind kind, ResourceData resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var source = new InlineMediaSource(resource.Data);
        var mimeType = new MediaMimeType(resource.MimeType);
        return kind switch
        {
            ResourceKind.Audio => new AudioContent(new AudioMedia(source, mimeType)),
            ResourceKind.Video => new VideoContent(new VideoMedia(source, mimeType)),
            ResourceKind.Document => new FileContent(new FileMedia(source, mimeType, resource.FileName)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported resource kind.")
        };
    }

    /// <summary>The formats the tool description and the rejection message name.</summary>
    public static string Formats(ResourceKind kind) => kind switch
    {
        ResourceKind.Audio => "WAV, MP3, AIFF, AAC, OGG, FLAC, or M4A audio",
        ResourceKind.Video => "MP4, MOV, WebM, AVI, FLV, MPEG, WMV, or 3GPP video",
        ResourceKind.Document => "PDF or UTF-8 plain text document",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported resource kind.")
    };

    private static string? DetectMimeType(ResourceKind kind, ReadOnlySpan<byte> data) => kind switch
    {
        ResourceKind.Audio => AudioFormat.DetectMimeType(data),
        ResourceKind.Video => VideoFormat.DetectMimeType(data),
        ResourceKind.Document => DocumentFormat.DetectMimeType(data),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported resource kind.")
    };
}
