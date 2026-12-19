using Crystal;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Files.Interfaces;

namespace CrystalCode.Engine.Plugins.Disk;

internal abstract class MultimodalClientDecorator(IStreamingMultimodalChatClient inner)
    : IMultimodalFileUploadClient, IDisposable
{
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

    protected abstract Task<MultimodalChatResponse> SendAsync(
        MultimodalChatRequest request,
        Func<MultimodalChatRequest, CancellationToken, Task<MultimodalChatResponse>> send,
        CancellationToken token);

    public abstract IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request, CancellationToken cancellationToken = default);

    public void Dispose() => (inner as IDisposable)?.Dispose();
}
