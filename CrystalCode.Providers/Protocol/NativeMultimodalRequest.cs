using System.Text;

using Crystal;
using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Reasoning;
using Crystal.Tools;

namespace CrystalCode.Providers.Protocol;

internal sealed class NativeMultimodalRequest
{
    private readonly Dictionary<string, MultimodalContent> _media = new(StringComparer.Ordinal);
    private readonly HashSet<ContentModality> _accepted = [ContentModality.Image];

    /// <param name="additionalModalities">
    /// Media beyond images that the native protocol can carry. Any other
    /// modality is rejected.
    /// </param>
    public NativeMultimodalRequest(params ContentModality[] additionalModalities)
    {
        ArgumentNullException.ThrowIfNull(additionalModalities);
        _accepted.UnionWith(additionalModalities);
    }

    /// <summary>
    /// Gets every media item by the placeholder token left in the flattened text.
    /// </summary>
    public IReadOnlyDictionary<string, MultimodalContent> Media => _media;

    public IReadOnlyDictionary<string, ImageContent> Images =>
        _media
            .Where(static pair => pair.Value is ImageContent)
            .ToDictionary(static pair => pair.Key, static pair => (ImageContent)pair.Value, StringComparer.Ordinal);

    public ChatRequest Convert(MultimodalChatRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var items = request.Items.Select(ConvertItem).ToArray();
        return new ChatRequest(items, request.Tools, request.Reasoning);
    }

    private ChatItem ConvertItem(MultimodalChatItem item) => item switch
    {
        MultimodalMessage message => new ChatMessage(
            new ChatRole(message.Role.Value),
            Flatten(message.Contents, message.Role == MultimodalChatRole.User)),
        MultimodalReasoningItem reasoning => new ChatReasoningItem(
            new ReasoningContent(
                reasoning.Content.Parts.Select(static part =>
                    new ReasoningText(
                        part.Content is TextContent text
                            ? text.Text
                            : throw new NotSupportedException("Image reasoning replay is unsupported."),
                        part.Kind == MultimodalReasoningKind.Trace
                            ? ReasoningTextKind.Trace
                            : ReasoningTextKind.Summary)),
                reasoning.Content.State)),
        MultimodalToolCall call when call.Contents.Count == 0 =>
            new ToolCall(
                call.CallId,
                call.Name,
                call.Arguments,
                call.InputKind),
        MultimodalToolCall => throw new NotSupportedException(
            "Multimodal tool-call content is unsupported."),
        MultimodalToolResult result => new ToolResult(
            result.CallId,
            Flatten(result.Contents, allowMedia: true),
            result.Status == MultimodalToolResultStatus.Success
                ? ToolResultStatus.Success
                : ToolResultStatus.Failure),
        _ => throw new NotSupportedException(
            $"Multimodal chat item {item.GetType().Name} is unsupported.")
    };

    private string Flatten(IReadOnlyList<MultimodalContent> contents, bool allowMedia)
    {
        var text = new StringBuilder();
        foreach (var content in contents)
        {
            switch (content)
            {
                case TextContent value:
                    text.Append(value.Text);
                    break;
                case ImageContent or AudioContent or VideoContent or FileContent
                    when allowMedia && _accepted.Contains(content.Modality):
                    var token = $"\u001fcrystal-media-{Guid.NewGuid():N}\u001f";
                    _media.Add(token, content);
                    text.Append(token);
                    break;
                case ImageContent or AudioContent or VideoContent or FileContent
                    when _accepted.Contains(content.Modality):
                    throw new NotSupportedException(
                        $"Native provider {content.Modality.Value} input is supported only in user messages and tool results.");
                default:
                    throw new NotSupportedException(
                        $"Multimodal input {content.Modality.Value} is unsupported.");
            }
        }

        return text.ToString();
    }
}
