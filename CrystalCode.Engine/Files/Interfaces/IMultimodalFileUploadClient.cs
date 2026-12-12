using Crystal;
using Crystal.Multimodal.Chat;

namespace CrystalCode.Engine.Files.Interfaces;

/// <summary>Optional upload support of an in-process multimodal client.</summary>
public interface IMultimodalFileUploadClient : IStreamingMultimodalChatClient
{
    /// <summary>Returns the effective upload input limit for this model and modality, or null when unsupported.</summary>
    long? GetMaximumUploadBytes(ContentModality modality);

    /// <summary>Returns the upload limit for attachments in ordinary multimodal requests.</summary>
    long? GetMaximumSessionUploadBytes(ContentModality modality) => null;

    /// <summary>
    /// Completes a validated inline description request. Clients with a smaller wire budget
    /// can use <paramref name="getContent"/> to upload the same bytes before sending.
    /// </summary>
    Task<MultimodalChatResponse> CompleteWithInlineFileAsync(
        MultimodalChatRequest request,
        Func<IAttachmentContent> getContent,
        CancellationToken cancellationToken = default) =>
        CompleteAsync(request, cancellationToken);

    /// <summary>
    /// Completes a request whose only attachment is a replayable stream over the supplied
    /// validated content. Use MultimodalFileRequests to prepare it before sending.
    /// </summary>
    Task<MultimodalChatResponse> CompleteWithUploadAsync(
        MultimodalChatRequest request,
        IAttachmentContent content,
        CancellationToken cancellationToken = default);
}
