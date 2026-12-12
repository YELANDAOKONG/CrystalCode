using Crystal.Media;
using Crystal.Multimodal;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files.Interfaces;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>Reads and validates resource bytes for tool and session input.</summary>
internal static class ResourceFile
{
    public const int MaximumBytes = ResourceKinds.MaximumAttachmentBytes;

    private const int SignatureBytes = 64;

    public static FileStream Open(string fullPath) => new(
        fullPath,
        FileMode.Open,
        FileAccess.Read,
        FileShare.Read,
        bufferSize: 81920,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    public static async Task<(MultimodalContent Resource, byte[] Bytes)> ReadInlineAsync(
        ResourceKind kind,
        Stream stream,
        int length,
        string fileName,
        CancellationToken cancellationToken)
    {
        if (length == 0)
        {
            throw new ResourceInputException($"The {ResourceKinds.Word(kind)} file is empty.");
        }

        var bytes = new byte[length];
        try
        {
            await stream.ReadExactlyAsync(bytes, cancellationToken);
        }
        catch (EndOfStreamException)
        {
            throw Changed(kind);
        }

        if (await stream.ReadAsync(new byte[1], cancellationToken) != 0)
        {
            throw Changed(kind);
        }

        return (FromBytes(kind, bytes, fileName), bytes);
    }

    public static MultimodalContent FromBytes(ResourceKind kind, ReadOnlyMemory<byte> bytes, string? fileName)
    {
        var mimeType = DetectMimeType(kind, bytes.Span) ?? throw Unsupported(kind);
        return CreateContent(kind, new InlineMediaSource(bytes), mimeType, fileName);
    }

    public static async Task<MultimodalContent> ReadUploadAsync(
        ResourceKind kind,
        IAttachmentContent content,
        string fileName,
        CancellationToken cancellationToken)
    {
        await using var reader = content.OpenRead();
        var header = new byte[(int)Math.Min(content.Length, SignatureBytes)];
        await reader.ReadExactlyAsync(header, cancellationToken);
        string? mimeType;
        if (kind == ResourceKind.Document && !DocumentFormat.IsPdf(header))
        {
            await using var text = content.OpenRead();
            mimeType = await DocumentFormat.IsPlainTextAsync(text, cancellationToken) ? "text/plain" : null;
        }
        else
        {
            mimeType = DetectMimeType(kind, header);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (mimeType is null)
        {
            throw Unsupported(kind);
        }

        var source = new ReplayableStreamMediaSource(token =>
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(content.OpenRead());
        }, content.Length);
        return CreateContent(kind, source, mimeType, fileName);
    }

    internal static (string MimeType, string? FileName, InlineMediaSource Source) InlineDetails(
        MultimodalContent content) => content switch
    {
        AudioContent { Audio.Source: InlineMediaSource source } audio => (audio.Audio.MimeType.Value, null, source),
        VideoContent { Video.Source: InlineMediaSource source } video => (video.Video.MimeType.Value, null, source),
        FileContent { File.Source: InlineMediaSource source } file => (file.File.MimeType.Value, file.File.FileName, source),
        _ => throw new ArgumentException("Expected an inline resource attachment.", nameof(content))
    };

    public static ResourceInputException Changed(ResourceKind kind) =>
        new($"The {ResourceKinds.Word(kind)} file changed while it was being read.");

    /// <summary>The formats the tool description and the rejection message name.</summary>
    public static string Formats(ResourceKind kind) => kind switch
    {
        ResourceKind.Image => ImageFormat.SupportedFormats,
        ResourceKind.Audio => "WAV, MP3, AIFF, AAC, OGG, FLAC, or M4A audio",
        ResourceKind.Video => "MP4, MOV, WebM, AVI, FLV, MPEG, WMV, or 3GPP video",
        ResourceKind.Document => "PDF or UTF-8 plain text document",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported resource kind.")
    };

    private static ResourceInputException Unsupported(ResourceKind kind) =>
        new($"The file is not a supported {Formats(kind)}.");

    private static MultimodalContent CreateContent(ResourceKind kind, MediaSource source, string mime, string? fileName)
    {
        var mimeType = new MediaMimeType(mime);
        return kind switch
        {
            ResourceKind.Image => new ImageContent(new ImageMedia(source, mimeType)),
            ResourceKind.Audio => new AudioContent(new AudioMedia(source, mimeType)),
            ResourceKind.Video => new VideoContent(new VideoMedia(source, mimeType)),
            ResourceKind.Document => new FileContent(new FileMedia(source, mimeType, fileName)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported resource kind.")
        };
    }

    internal static bool MatchesMimeType(ResourceKind kind, string mimeType, ReadOnlySpan<byte> data) =>
        ResourceKinds.All.Contains(kind) && !data.IsEmpty && data.Length <= ResourceKinds.SessionStorageLimit(kind)
        && string.Equals(DetectMimeType(kind, data), mimeType, StringComparison.Ordinal);

    private static string? DetectMimeType(ResourceKind kind, ReadOnlySpan<byte> data) => kind switch
    {
        ResourceKind.Image => ImageFormat.DetectMimeType(data),
        ResourceKind.Audio => AudioFormat.DetectMimeType(data),
        ResourceKind.Video => VideoFormat.DetectMimeType(data),
        ResourceKind.Document => DocumentFormat.DetectMimeType(data),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported resource kind.")
    };
}
