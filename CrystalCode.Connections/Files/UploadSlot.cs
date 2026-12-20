using Crystal.Media;
using Crystal.Multimodal;

using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Responses;

namespace CrystalCode.Connections.Files;

/// <summary>A local part eligible for a multipart upload, preserving its original position and modality.</summary>
internal sealed record UploadSlot(MultimodalContent Part, MediaSource Source, string Mime)
{
    public static UploadSlot? From(MultimodalContent part) => part switch
    {
        ImageContent image => new(part, image.Image.Source, image.Image.MimeType.Value),
        AudioContent audio => new(part, audio.Audio.Source, ResponsesMultimodalCodec.AudioType(audio.Audio.MimeType.Value)),
        VideoContent video => new(part, video.Video.Source, video.Video.MimeType.Value is "video/mov"
            ? "video/quicktime" : video.Video.MimeType.Value),
        FileContent file => new(part, file.File.Source, file.File.MimeType.Value),
        _ => null
    };

    public MultimodalContent WithId(string id)
    {
        var source = ProviderFileSource.Create(id, Source.Length);
        return Part switch
        {
            ImageContent image => new ImageContent(new ImageMedia(source, image.Image.MimeType)),
            AudioContent audio => new AudioContent(new AudioMedia(source, audio.Audio.MimeType)),
            VideoContent video => new VideoContent(new VideoMedia(source, video.Video.MimeType)),
            FileContent file => new FileContent(new FileMedia(source, file.File.MimeType, file.File.FileName)),
            _ => throw new NotSupportedException("Unsupported upload content.")
        };
    }
}
