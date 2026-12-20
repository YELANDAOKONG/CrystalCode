using System.Collections.Immutable;

using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;

using CrystalCode.Connections.Files;
using CrystalCode.Engine.Configuration;
using CrystalCode.Providers.Gemini;

namespace CrystalCode.Connections.Gemini;

/// <summary>Replaces ordered local media slots with Files API references at the Gemini wire boundary.</summary>
internal sealed class GeminiSessionFileRequest
{
    // Files API ids have at most forty characters. Measure with that length before uploading.
    private static readonly Uri Placeholder = new("https://generativelanguage.googleapis.com/v1beta/files/" + new string('a', 40));

    private readonly MultimodalChatRequest _request;
    private readonly Slot[] _uploads;

    public GeminiSessionFileRequest(
        MultimodalChatRequest request, GeminiMultimodalProvider model, int limit, bool stream, FileUploadPolicy policy)
    {
        _request = request;
        var candidates = request.Items.SelectMany((item, index) => Slots(item, index)).ToArray();
        bool Required(Slot slot) =>
            slot.Source.Length > ResourceKinds.MaximumAttachmentBytes || policy.ShouldUpload(slot.Source.Length);
        var required = candidates.Where(Required).ToArray();
        _uploads = required;
        var measured = required.Length == 0 ? request : Replace(_ => Placeholder);
        var inlineBytes = candidates.Sum(slot => !Required(slot)
            ? EncodedLength(slot.Source.Length!.Value) : 0);
        if (inlineBytes <= limit && model.MeasureRequest(measured, stream) <= limit)
        {
            return;
        }

        _uploads = candidates;
        if (model.MeasureRequest(Replace(_ => Placeholder), stream) > limit)
        {
            throw new GeminiException("The model request is too large. Trim older attachments or reduce the input.", 413);
        }
    }

    public IEnumerable<(InlineMediaSource Source, MediaMimeType MimeType)> Uploads =>
        _uploads.Select(slot => (slot.Source, GeminiUploadMultimodalClient.UploadMimeType(slot.Content)));

    public MultimodalChatRequest WithReferences(ImmutableArray<GeminiUploadedFile> references) =>
        Replace(index => references[index].Uri);

    private MultimodalChatRequest Replace(Func<int, Uri> uri)
    {
        if (_uploads.Length == 0)
        {
            return _request;
        }

        var locations = _uploads.Select((slot, index) => (slot, index)).ToLookup(pair => pair.slot.Item);
        var items = _request.Items.ToArray();
        foreach (var group in locations)
        {
            var item = items[group.Key];
            var parts = Parts(item).ToArray();
            foreach (var (slot, index) in group)
            {
                parts[slot.Part] = GeminiUploadMultimodalClient.WithReference(
                    slot.Content, new UriMediaSource(uri(index), slot.Source.Length),
                    GeminiUploadMultimodalClient.UploadMimeType(slot.Content));
            }

            items[group.Key] = item switch
            {
                MultimodalMessage message => new MultimodalMessage(message.Role, parts),
                MultimodalToolResult result => new MultimodalToolResult(result.CallId, parts, result.Status),
                _ => item
            };
        }

        return new MultimodalChatRequest(items, _request.Tools, _request.Reasoning, _request.JsonOutput);
    }

    private static IEnumerable<Slot> Slots(MultimodalChatItem item, int itemIndex)
    {
        var parts = Parts(item);
        for (var part = 0; part < parts.Count; part++)
        {
            var content = parts[part];
            var source = content switch
            {
                ImageContent image => image.Image.Source,
                AudioContent audio => audio.Audio.Source,
                VideoContent video => video.Video.Source,
                FileContent file => file.File.Source,
                _ => null
            };
            if (source is InlineMediaSource inline)
            {
                yield return new Slot(itemIndex, part, content, inline);
            }
        }
    }

    private static IReadOnlyList<MultimodalContent> Parts(MultimodalChatItem item) => item switch
    {
        MultimodalMessage message => message.Contents,
        MultimodalToolResult result => result.Contents,
        _ => []
    };

    private static long EncodedLength(long length) => (length + 2) / 3 * 4;

    private sealed record Slot(int Item, int Part, MultimodalContent Content, InlineMediaSource Source);
}
