using System.Collections.Immutable;
using System.Runtime.CompilerServices;

using Crystal.Multimodal.Chat;

using CrystalCode.Storage.Files;

namespace CrystalCode.Engine.Files;

/// <summary>Prepares provider-encoded attachments immediately before a multimodal request is sent.</summary>
public sealed class MultimodalFileRequests
{
    private readonly string _homeDirectory;
    private readonly FileReferencePreparation _preparation;
    private readonly SemaphoreSlim _storeGate = new(1);
    private RemoteFileReferenceStore? _store;

    internal MultimodalFileRequests(string homeDirectory, Action<int, int>? reportUploads = null)
    {
        _homeDirectory = homeDirectory;
        _preparation = new FileReferencePreparation(OpenStoreAsync, reportUploads: reportUploads);
    }

    public Task<MultimodalChatResponse> CompleteAsync<T>(
        IReadOnlyList<FileRequestAttachment<T>> attachments,
        Func<ImmutableArray<T>, CancellationToken, Task<MultimodalChatResponse>> send,
        CancellationToken cancellationToken = default) where T : class =>
        _preparation.SendAsync(Prepare(attachments), send, MissingReferenceIndex, cancellationToken);

    public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync<T>(
        IReadOnlyList<FileRequestAttachment<T>> attachments,
        Func<ImmutableArray<T>, CancellationToken, IAsyncEnumerable<MultimodalChatStreamEvent>> send,
        [EnumeratorCancellation] CancellationToken cancellationToken = default) where T : class
    {
        await foreach (var item in _preparation.StreamAsync(Prepare(attachments), send, MissingReferenceIndex, cancellationToken))
        {
            yield return item;
        }
    }

    private ImmutableArray<Func<CancellationToken, Task<PreparedFileReference<T>>>> Prepare<T>(
        IReadOnlyList<FileRequestAttachment<T>> attachments) where T : class
    {
        ArgumentNullException.ThrowIfNull(attachments);
        var plans = ImmutableArray.CreateBuilder<Func<CancellationToken, Task<PreparedFileReference<T>>>>(attachments.Count);
        foreach (var attachment in attachments)
        {
            ArgumentNullException.ThrowIfNull(attachment);
            var index = plans.Count;
            plans.Add(token => PrepareAttachmentAsync(attachment, index, token));
        }

        return plans.MoveToImmutable();
    }

    private async Task<PreparedFileReference<T>> PrepareAttachmentAsync<T>(
        FileRequestAttachment<T> attachment, int index, CancellationToken cancellationToken) where T : class
    {
        try
        {
            return await attachment.PrepareAsync(_preparation, cancellationToken);
        }
        catch (Exception exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new FileAttachmentPreparationException(index, exception);
        }
    }

    private static int? MissingReferenceIndex(Exception exception) =>
        exception is RemoteFileReferenceMissingException missing ? missing.AttachmentIndex : null;

    private async Task<RemoteFileReferenceStore> OpenStoreAsync(CancellationToken cancellationToken)
    {
        await _storeGate.WaitAsync(cancellationToken);
        try
        {
            return _store ??= await RemoteFileReferenceStore.OpenAsync(_homeDirectory, cancellationToken: cancellationToken);
        }
        finally
        {
            _storeGate.Release();
        }
    }
}
