using System.Text.RegularExpressions;

using Crystal.Chat;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Reasoning;
using Crystal.Tools;

namespace CrystalCode.Engine.Sessions.Transcripts;

/// <summary>Projects the text transcript and referenced images onto Crystal contracts.</summary>
public static class MultimodalTranscript
{
    public static IReadOnlyList<MultimodalChatItem> Convert(
        IReadOnlyList<ChatItem> items,
        IDictionary<int, ImageAttachment> images) => Convert(items, images, null);

    internal static IReadOnlyList<MultimodalChatItem> Convert(
        IReadOnlyList<ChatItem> items,
        IDictionary<int, ImageAttachment> images,
        IReadOnlyDictionary<string, List<MultimodalContent>>? pendingResources)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(images);
        var result = items.Select(item => ConvertItem(item, images)).ToArray();
        if (pendingResources is null || pendingResources.Count == 0)
        {
            return result;
        }

        var attached = new HashSet<string>(StringComparer.Ordinal);
        for (var index = result.Length - 1; index >= 0; index--)
        {
            if (result[index] is MultimodalToolResult toolResult
                && pendingResources.TryGetValue(toolResult.CallId, out var resources)
                && attached.Add(toolResult.CallId)
                && toolResult.Status == MultimodalToolResultStatus.Success)
            {
                result[index] = new MultimodalToolResult(toolResult.CallId,
                    toolResult.Contents.Concat(resources), toolResult.Status);
            }
        }

        return result;
    }

    private static MultimodalChatItem ConvertItem(
        ChatItem item,
        IDictionary<int, ImageAttachment> images) => item switch
    {
        ChatMessage message => new MultimodalMessage(
            new MultimodalChatRole(message.Role.Value),
            message.Role == ChatRole.User
                ? ConvertMessage(message.Text, images)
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
            ConvertMessage(result.Text, images),
            result.Status == ToolResultStatus.Success
                ? MultimodalToolResultStatus.Success
                : MultimodalToolResultStatus.Failure),
        _ => throw new NotSupportedException(
            $"Multimodal transcript does not support {item.GetType().Name}.")
    };

    private static IReadOnlyList<MultimodalContent> ConvertMessage(
        string text,
        IDictionary<int, ImageAttachment> images)
    {
        var contents = new List<MultimodalContent>();
        var cursor = 0;
        foreach (Match match in AttachmentMarkerText.ImageMatches(text))
        {
            if (!int.TryParse(match.Groups[1].Value, out var number)
                || !images.TryGetValue(number, out var image))
            {
                continue;
            }

            if (match.Index > cursor)
            {
                contents.Add(new TextContent(
                    AttachmentMarkerText.Display(text[cursor..match.Index])));
            }

            contents.Add(new ImageContent(new ImageMedia(
                image.Uri is null
                    ? new InlineMediaSource(image.Data!.Value)
                    : new UriMediaSource(image.Uri),
                new MediaMimeType(image.MimeType))));
            cursor = match.Index + match.Length;
        }

        if (cursor < text.Length || contents.Count == 0)
        {
            contents.Add(new TextContent(AttachmentMarkerText.Display(text[cursor..])));
        }

        return contents;
    }
}
