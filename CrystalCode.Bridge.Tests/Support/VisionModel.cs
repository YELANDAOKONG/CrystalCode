using System.Runtime.CompilerServices;

using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Files.Interfaces;

namespace CrystalCode.Bridge.Tests.Support;

/// <summary>An image-capable model that answers every request with one line.</summary>
internal sealed class VisionModel : IMultimodalFileUploadClient
{
    public MultimodalChatCapabilities Capabilities { get; } = new(
        [new MultimodalContentCapability(ContentModality.Text),
            new MultimodalContentCapability(ContentModality.Image, [MediaSourceKind.Inline, MediaSourceKind.Uri]),
            new MultimodalContentCapability(ContentModality.Audio, [MediaSourceKind.Inline]),
            new MultimodalContentCapability(ContentModality.Video, [MediaSourceKind.Inline]),
            new MultimodalContentCapability(ContentModality.File, [MediaSourceKind.Inline])],
        [new MultimodalContentCapability(ContentModality.Text)], supportsTools: true);

    public List<MultimodalChatRequest> Requests { get; } = [];

    public int? MaximumUploadBytes { get; init; }

    public Func<Action<bool>?>? UploadActivity { get; set; }

    public long? GetMaximumUploadBytes(ContentModality modality) => MaximumUploadBytes;

    public long? GetMaximumSessionUploadBytes(ContentModality modality) => MaximumUploadBytes;

    public Task<MultimodalChatResponse> CompleteWithUploadAsync(
        MultimodalChatRequest request, IAttachmentContent content, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Func<CancellationToken, Task>? BeforeFirstResponse { get; init; }

    public Task<MultimodalChatResponse> CompleteAsync(MultimodalChatRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        bool first;
        lock (Requests)
        {
            first = Requests.Count == 0;
            Requests.Add(request);
        }

        var report = MaximumUploadBytes is null ? null : UploadActivity?.Invoke();
        report?.Invoke(true);
        try
        {
            if (first && BeforeFirstResponse is { } beforeFirstResponse)
            {
                await beforeFirstResponse(cancellationToken);
            }
        }
        finally
        {
            report?.Invoke(false);
        }

        await Task.Yield();
        yield return new MultimodalMessageStarted(0, 0, MultimodalChatRole.Assistant);
        yield return new MultimodalMessageTextDelta(0, 0, 0, "I see it");
        yield return new MultimodalChatCandidateCompleted(0, FinishReason.Stop);
    }
}
