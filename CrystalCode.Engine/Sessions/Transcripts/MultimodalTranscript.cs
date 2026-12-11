using System.Globalization;
using System.Text;

using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Engine.Configuration;

namespace CrystalCode.Engine.Sessions.Transcripts;

/// <summary>Projects the text transcript and referenced attachments onto Crystal contracts.</summary>
public static class MultimodalTranscript
{
    public static IReadOnlyList<MultimodalChatItem> Convert(
        IReadOnlyList<ChatItem> items,
        IDictionary<int, ImageAttachment> images) => Convert(items, images, null);

    internal static IReadOnlyList<MultimodalChatItem> Convert(
        IReadOnlyList<ChatItem> items,
        IDictionary<int, ImageAttachment> images,
        IReadOnlyDictionary<string, List<MultimodalContent>>? pendingResources,
        IReadOnlyDictionary<(ResourceKind Kind, int Number), MultimodalContent>? resources = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(images);
        var result = items.Select(item => ConvertItem(item, images, resources)).ToArray();
        if (pendingResources is null || pendingResources.Count == 0)
        {
            return result;
        }

        var attached = new HashSet<string>(StringComparer.Ordinal);
        for (var index = result.Length - 1; index >= 0; index--)
        {
            if (result[index] is MultimodalToolResult toolResult
                && pendingResources.TryGetValue(toolResult.CallId, out var toolResources)
                && attached.Add(toolResult.CallId)
                && toolResult.Status == MultimodalToolResultStatus.Success)
            {
                result[index] = new MultimodalToolResult(toolResult.CallId,
                    toolResult.Contents.Concat(toolResources), toolResult.Status);
            }
        }

        return result;
    }

    private static MultimodalChatItem ConvertItem(
        ChatItem item,
        IDictionary<int, ImageAttachment> images,
        IReadOnlyDictionary<(ResourceKind Kind, int Number), MultimodalContent>? resources) => item switch
    {
        ChatMessage message => new MultimodalMessage(
            new MultimodalChatRole(message.Role.Value),
            message.Role == ChatRole.User
                ? ConvertContent(SessionContentCodec.DecodeLegacy(message.Text), images, resources)
                : [new TextContent(AttachmentMarkerText.Display(message.Text))]),
        ChatReasoningItem reasoning => new MultimodalReasoningItem(
            new MultimodalReasoningContent(
                reasoning.Content.TextSegments.Select(static text =>
                    new MultimodalReasoningPart(
                        new TextContent(text.Text),
                        text.Kind == ReasoningTextKind.Trace
                            ? MultimodalReasoningKind.Trace
                            : MultimodalReasoningKind.Summary)),
                reasoning.Content.State)),
        ToolCall call => new MultimodalToolCall(
            call.CallId,
            call.Name,
            call.Arguments,
            call.InputKind),
        ToolResult result => new MultimodalToolResult(
            result.CallId,
            ConvertContent(SessionContentCodec.DecodeLegacy(result.Text), images),
            result.Status == ToolResultStatus.Success
                ? MultimodalToolResultStatus.Success
                : MultimodalToolResultStatus.Failure),
        _ => throw new NotSupportedException(
            $"Multimodal transcript does not support {item.GetType().Name}.")
    };

    internal static IReadOnlyList<MultimodalContent> ConvertContent(
        IEnumerable<SessionContentPart> parts,
        IDictionary<int, ImageAttachment> images,
        IReadOnlyDictionary<(ResourceKind Kind, int Number), MultimodalContent>? resources = null)
    {
        var contents = new List<MultimodalContent>();
        var text = new StringBuilder();
        foreach (var part in parts)
        {
            switch (part)
            {
                case SessionTextPart literal:
                    text.Append(literal.Text);
                    break;
                case SessionAttachmentPart attachment:
                    var key = (attachment.Kind, attachment.Number);
                    var content = ResolveAttachment(key, images, resources);
                    if (content is null)
                    {
                        text.Append(CultureInfo.InvariantCulture,
                            $"[{ResourceKinds.Title(attachment.Kind)} #{attachment.Number}]");
                        break;
                    }

                    if (text.Length > 0)
                    {
                        contents.Add(new TextContent(text.ToString()));
                        text.Clear();
                    }

                    contents.Add(content);
                    break;
                default:
                    throw new ArgumentException("Unsupported session content part.", nameof(parts));
            }
        }

        if (text.Length > 0 || contents.Count == 0)
        {
            contents.Add(new TextContent(text.ToString()));
        }

        return contents;
    }

    private static MultimodalContent? ResolveAttachment(
        (ResourceKind Kind, int Number) key,
        IDictionary<int, ImageAttachment> images,
        IReadOnlyDictionary<(ResourceKind Kind, int Number), MultimodalContent>? resources)
    {
        if (key.Kind != ResourceKind.Image)
        {
            return resources?.GetValueOrDefault(key);
        }

        return images.TryGetValue(key.Number, out var image) ? ImagePart(image) : null;
    }

    private static ImageContent ImagePart(ImageAttachment image) => new(new ImageMedia(
        image.Uri is null ? new InlineMediaSource(image.Data!.Value) : new UriMediaSource(image.Uri),
        new MediaMimeType(image.MimeType)));
}
