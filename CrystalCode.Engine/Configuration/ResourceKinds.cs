using Crystal;
using Crystal.Media;
using Crystal.Multimodal.Chat;

namespace CrystalCode.Engine.Configuration;

/// <summary>Names and catalog checks for each <see cref="ResourceKind"/>.</summary>
public static class ResourceKinds
{
    public const int MaximumAttachmentBytes = 20 * 1024 * 1024;
    public const int MaximumSessionUploadBytes = 100_000_000;

    internal static int SessionStorageLimit(ResourceKind kind) =>
        kind == ResourceKind.Image ? MaximumAttachmentBytes : MaximumSessionUploadBytes;

    public static IReadOnlyList<ResourceKind> All { get; } = [ResourceKind.Image, ResourceKind.Audio, ResourceKind.Video, ResourceKind.Document];

    /// <summary>The lowercase word used in commands, ids, and config fields.</summary>
    public static string Word(ResourceKind kind) => kind switch
    {
        ResourceKind.Image => "image",
        ResourceKind.Audio => "audio",
        ResourceKind.Video => "video",
        ResourceKind.Document => "document",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown resource kind.")
    };

    public static string Title(ResourceKind kind) => kind switch
    {
        ResourceKind.Image => "Image",
        ResourceKind.Audio => "Audio",
        ResourceKind.Video => "Video",
        ResourceKind.Document => "Document",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown resource kind.")
    };

    public static bool TryParse(string? text, out ResourceKind kind)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(text, Word(candidate), StringComparison.OrdinalIgnoreCase))
            {
                kind = candidate;
                return true;
            }
        }

        kind = ResourceKind.Image;
        return false;
    }

    /// <summary>Identifies a supported non-image attachment from its media type or file name.</summary>
    public static bool TryIdentifyAttachment(string? mediaType, string? fileName, out ResourceKind kind)
    {
        var mime = mediaType?.Split(';', 2)[0].Trim().ToLowerInvariant();
        kind = mime switch
        {
            not null when mime.StartsWith("audio/", StringComparison.Ordinal) => ResourceKind.Audio,
            not null when mime.StartsWith("video/", StringComparison.Ordinal) => ResourceKind.Video,
            "application/pdf" or "text/plain" => ResourceKind.Document,
            _ => Path.GetExtension(fileName)?.ToLowerInvariant() switch
            {
                ".wav" or ".mp3" or ".aiff" or ".aif" or ".aac" or ".ogg" or ".flac" or ".m4a" => ResourceKind.Audio,
                ".mp4" or ".mov" or ".webm" or ".avi" or ".flv" or ".mpeg" or ".mpg" or ".wmv" or ".3gp" or ".3gpp" => ResourceKind.Video,
                ".pdf" or ".txt" => ResourceKind.Document,
                _ => ResourceKind.Image
            }
        };
        return kind != ResourceKind.Image;
    }

    /// <summary>Whether the catalog model accepts the input the kind describes.</summary>
    public static bool Accepts(ModelSettings model, ResourceKind kind)
    {
        ArgumentNullException.ThrowIfNull(model);
        return kind switch
        {
            ResourceKind.Image => model.ImageInput,
            ResourceKind.Audio => model.AudioInput,
            ResourceKind.Video => model.VideoInput,
            ResourceKind.Document => model.FileInput,
            _ => false
        };
    }

    internal static bool AcceptsInline(ResourceKind kind, ModelSettings model, MultimodalChatCapabilities capabilities) =>
        Accepts(model, kind) && capabilities.Inputs.Any(input => input.Modality == Modality(kind)
            && input.SourceKinds.Contains(MediaSourceKind.Inline));

    /// <summary>The Crystal modality a description request carries for the kind.</summary>
    public static ContentModality Modality(ResourceKind kind) => kind switch
    {
        ResourceKind.Image => ContentModality.Image,
        ResourceKind.Audio => ContentModality.Audio,
        ResourceKind.Video => ContentModality.Video,
        ResourceKind.Document => ContentModality.File,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown resource kind.")
    };

    /// <summary>The <c>providers.json</c> flag the model must declare.</summary>
    public static string InputFlag(ResourceKind kind) =>
        kind == ResourceKind.Document ? "fileInput" : Word(kind) + "Input";
}
