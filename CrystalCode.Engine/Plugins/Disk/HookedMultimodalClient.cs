using System.Runtime.CompilerServices;

using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Plugins.Hooks;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>Projects text blocks while keeping attachment data and upload handles private.</summary>
internal sealed class HookedMultimodalClient(
    IStreamingMultimodalChatClient inner,
    PluginHookPipeline hooks,
    PluginModelPurpose purpose) : MultimodalClientDecorator(inner)
{
    private static readonly Dictionary<int, string> NoMedia = [];

    protected override async Task<MultimodalChatResponse> SendAsync(
        MultimodalChatRequest request,
        Func<MultimodalChatRequest, CancellationToken, Task<MultimodalChatResponse>> send,
        CancellationToken token)
    {
        var response = await send(await PrepareAsync(request, token), token);
        await ReportAsync(response, token);
        return response;
    }

    private ValueTask ReportAsync(MultimodalChatResponse response, CancellationToken token)
    {
        if (!hooks.ObserveResponses || response.Candidates.Count == 0)
        {
            return ValueTask.CompletedTask;
        }

        var candidate = response.Candidates[0];
        return hooks.OnModelResponseAsync(purpose, candidate.FinishReason, Project(candidate.Items),
            response.Usage, NoMedia, token);
    }

    public override async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var prepared = await PrepareAsync(request, cancellationToken);
        List<MultimodalChatStreamEvent>? events = hooks.ObserveResponses ? [] : null;
        await foreach (var item in Inner.StreamAsync(prepared, cancellationToken))
        {
            // Preserve block indices and roles without retaining attachment payloads.
            if (events is not null && item is not (MultimodalMessageContentReceived { Content: not TextContent }
                or MultimodalReasoningContentReceived { Content: not TextContent } or MultimodalToolCallContentReceived))
            {
                events.Add(item);
            }
            yield return item;
        }

        if (events is null)
        {
            yield break;
        }

        MultimodalChatResponse response;
        try
        {
            response = MultimodalResponseStream.Assemble(events);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // An incomplete stream must still reach the plugin client unchanged.
            yield break;
        }

        await ReportAsync(response, cancellationToken);
    }

    private static ChatItem[] Project(IEnumerable<MultimodalChatItem> items) =>
        items.SelectMany(ProjectItem).ToArray();

    private static IEnumerable<ChatItem> ProjectItem(MultimodalChatItem item)
    {
        switch (item)
        {
            case MultimodalMessage message:
                foreach (var text in message.Contents.OfType<TextContent>())
                {
                    yield return new ChatMessage(new ChatRole(message.Role.Value), text.Text);
                }
                break;
            case MultimodalReasoningItem reasoning:
                var segments = reasoning.Content.Parts
                    .Where(part => part.Content is TextContent { Text.Length: > 0 })
                    .Select(part => new ReasoningText(((TextContent)part.Content).Text,
                        part.Kind == MultimodalReasoningKind.Trace ? ReasoningTextKind.Trace : ReasoningTextKind.Summary))
                    .ToArray();
                if (segments.Length > 0 || reasoning.Content.State is not null)
                {
                    yield return new ChatReasoningItem(new ReasoningContent(segments, reasoning.Content.State));
                }
                break;
            case MultimodalToolCall call:
                yield return new ToolCall(call.CallId, call.Name, call.Arguments, call.InputKind);
                break;
            case MultimodalToolResult result:
                yield return new ToolResult(result.CallId,
                    string.Concat(result.Contents.OfType<TextContent>().Select(text => text.Text)),
                    result.Status == MultimodalToolResultStatus.Success ? ToolResultStatus.Success : ToolResultStatus.Failure);
                break;
        }
    }

    private async Task<MultimodalChatRequest> PrepareAsync(MultimodalChatRequest request, CancellationToken token)
    {
        var original = Project(request.Items);
        var items = await hooks.PrepareModelAsync(purpose, original, NoMedia, false, token, preserveTextBlocks: true);
        if (items.SequenceEqual(original))
        {
            return request;
        }

        var messages = items.OfType<ChatMessage>().ToArray();
        var index = 0;
        var updated = request.Items.Select(item => item is MultimodalMessage message
            ? new MultimodalMessage(message.Role, message.Contents.Select(content => content is TextContent
                ? new TextContent(messages[index++].Text)
                : content))
            : item);
        return new MultimodalChatRequest(updated, request.Tools, request.Reasoning, request.JsonOutput);
    }
}
