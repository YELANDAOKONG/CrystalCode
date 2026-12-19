using System.Runtime.CompilerServices;

using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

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
        if (hooks.ObserveResponses && response.Candidates.Count > 0)
        {
            var candidate = response.Candidates[0];
            await hooks.OnModelResponseAsync(purpose, candidate.FinishReason, Project(candidate.Items),
                response.Usage, NoMedia, token);
        }

        return response;
    }

    public override async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var prepared = await PrepareAsync(request, cancellationToken);
        var observer = hooks.ObserveResponses ? new ModelStreamObserver(hooks, purpose) : null;
        await foreach (var item in Inner.StreamAsync(prepared, cancellationToken))
        {
            observer?.Apply(item);
            yield return item;
        }

        if (observer is not null)
        {
            await observer.CompleteAsync(cancellationToken);
        }
    }

    private static ChatMessage[] Project(IEnumerable<MultimodalChatItem> items) =>
        items.OfType<MultimodalMessage>().SelectMany(message => message.Contents.OfType<TextContent>()
            .Select(text => new ChatMessage(new ChatRole(message.Role.Value), text.Text))).ToArray();

    private async Task<MultimodalChatRequest> PrepareAsync(MultimodalChatRequest request, CancellationToken token)
    {
        var original = Project(request.Items);
        var items = await hooks.PrepareModelAsync(purpose, original, NoMedia, false, token, preserveTextBlocks: true);
        if (items.SequenceEqual(original))
        {
            return request;
        }

        var index = 0;
        var updated = request.Items.Select(item => item is MultimodalMessage message
            ? new MultimodalMessage(message.Role, message.Contents.Select(content => content is TextContent
                ? new TextContent(((ChatMessage)items[index++]).Text)
                : content))
            : item);
        return new MultimodalChatRequest(updated, request.Tools, request.Reasoning, request.JsonOutput);
    }
}
