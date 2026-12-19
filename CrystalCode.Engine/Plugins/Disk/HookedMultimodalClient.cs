using System.Runtime.CompilerServices;

using Crystal;
using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Plugins.Hooks;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>Projects text blocks while keeping attachment data and upload handles private.</summary>
internal sealed class HookedMultimodalClient(
    IStreamingMultimodalChatClient inner,
    PluginHookPipeline hooks,
    PluginModelPurpose purpose) : IMultimodalFileUploadClient, IDisposable
{
    private static readonly Dictionary<int, string> NoMedia = [];

    internal IStreamingMultimodalChatClient Inner => inner;
    public MultimodalChatCapabilities Capabilities => inner.Capabilities;

    public long? GetMaximumUploadBytes(ContentModality modality) =>
        (inner as IMultimodalFileUploadClient)?.GetMaximumUploadBytes(modality);

    public long? GetMaximumSessionUploadBytes(ContentModality modality) =>
        (inner as IMultimodalFileUploadClient)?.GetMaximumSessionUploadBytes(modality);

    public Task<MultimodalChatResponse> CompleteAsync(
        MultimodalChatRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(request, inner.CompleteAsync, cancellationToken);

    public Task<MultimodalChatResponse> CompleteWithInlineFileAsync(
        MultimodalChatRequest request, Func<IAttachmentContent> getContent, CancellationToken cancellationToken = default) =>
        inner is IMultimodalFileUploadClient upload
            ? SendAsync(request, (prepared, token) => upload.CompleteWithInlineFileAsync(prepared, getContent, token), cancellationToken)
            : CompleteAsync(request, cancellationToken);

    public Task<MultimodalChatResponse> CompleteWithUploadAsync(
        MultimodalChatRequest request, IAttachmentContent content, CancellationToken cancellationToken = default) =>
        SendAsync(request, (prepared, token) =>
            ((IMultimodalFileUploadClient)inner).CompleteWithUploadAsync(prepared, content, token), cancellationToken);

    private async Task<MultimodalChatResponse> SendAsync(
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

    public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var prepared = await PrepareAsync(request, cancellationToken);
        var observer = hooks.ObserveResponses ? new ModelStreamObserver(hooks, purpose) : null;
        await foreach (var item in inner.StreamAsync(prepared, cancellationToken))
        {
            observer?.Apply(item);
            yield return item;
        }

        if (observer is not null)
        {
            await observer.CompleteAsync(cancellationToken);
        }
    }

    public void Dispose() => (inner as IDisposable)?.Dispose();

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
