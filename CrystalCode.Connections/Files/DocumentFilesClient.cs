using System.Collections.Immutable;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Plugins.Clients;


namespace CrystalCode.Connections.Files;

/// <summary>Prepares reusable and request-owned media IDs for Messages and Responses.</summary>
internal sealed class DocumentFilesClient(
    IStreamingMultimodalChatClient model, MultipartFilesClient files, MultimodalFileRequests requests,
    Func<ProviderRequestContext> context, long maximumDocumentBytes, long? combinedDocumentBytes,
    Func<MultimodalChatRequest, bool, int>? measure = null, int? maximumRequestBytes = null)
    : IMultimodalFileUploadClient, IDisposable
{
    // Hosted video accepts inline bytes at this wrapper's boundary. Only the
    // underlying wire codec requires a previously uploaded reference.
    public MultimodalChatCapabilities Capabilities { get; } = new(
        model.Capabilities.Inputs.Select(input => input.Modality == ContentModality.Video
            ? new MultimodalContentCapability(ContentModality.Video, [MediaSourceKind.Inline])
            : input),
        model.Capabilities.Outputs, model.Capabilities.SupportsTools, model.Capabilities.SupportsReasoningOptions);

    public long? GetMaximumUploadBytes(ContentModality modality)
    {
        if (!Capabilities.Inputs.Any(input => input.Modality == modality))
        {
            return null;
        }

        return modality.Value switch
        {
            "image" => ResourceKinds.MaximumAttachmentBytes,
            "audio" or "video" => ResourceKinds.MaximumSessionUploadBytes,
            "file" => maximumDocumentBytes,
            _ => null
        };
    }

    public long? GetMaximumSessionUploadBytes(ContentModality modality) => GetMaximumUploadBytes(modality);

    public Task<MultimodalChatResponse> CompleteAsync(MultimodalChatRequest request, CancellationToken cancellationToken = default) =>
        CompletePreparedAsync(request, null, cancellationToken);

    public Task<MultimodalChatResponse> CompleteWithUploadAsync(
        MultimodalChatRequest request, IAttachmentContent content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        return CompletePreparedAsync(request, content, cancellationToken);
    }

    private async Task<MultimodalChatResponse> CompletePreparedAsync(
        MultimodalChatRequest request, IAttachmentContent? description, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var slots = SelectUploads(request, stream: false, description);
        if (slots.Length == 0)
        {
            return await model.CompleteAsync(request, token);
        }

        var owned = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            return await requests.CompleteAsync(Prepare(slots, description, owned), async (references, cancellationToken) =>
            {
                try
                {
                    return await model.CompleteAsync(WithReferences(request, slots, index => references[index].Id), cancellationToken);
                }
                catch (ChatProviderException failure)
                {
                    throw await ClassifyAsync(failure, references, owned, cancellationToken);
                }
            }, token);
        }
        finally
        {
            await DeleteAsync(owned);
        }
    }

    public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var slots = SelectUploads(request, stream: true, description: null);
        var owned = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var stream = slots.Length == 0 ? model.StreamAsync(request, cancellationToken)
                : requests.StreamAsync(Prepare(slots, null, owned), SendAsync, cancellationToken);
            await foreach (var item in stream)
            {
                yield return item;
            }
        }
        finally
        {
            await DeleteAsync(owned);
        }

        async IAsyncEnumerable<MultimodalChatStreamEvent> SendAsync(
            ImmutableArray<UploadedFile> references, [EnumeratorCancellation] CancellationToken token)
        {
            var prepared = WithReferences(request, slots, index => references[index].Id);
            await using var enumerator = model.StreamAsync(prepared, token).GetAsyncEnumerator(token);
            while (await MoveNextAsync())
            {
                yield return enumerator.Current;
            }

            async ValueTask<bool> MoveNextAsync()
            {
                try
                {
                    return await enumerator.MoveNextAsync();
                }
                catch (ChatProviderException failure)
                {
                    throw await ClassifyAsync(failure, references, owned, token);
                }
            }
        }
    }

    private UploadSlot[] SelectUploads(MultimodalChatRequest request, bool stream, IAttachmentContent? description)
    {
        ArgumentNullException.ThrowIfNull(request);
        var slots = request.Items.SelectMany(Parts)
            .Where(part => GetMaximumUploadBytes(part.Modality) is not null)
            .Select(UploadSlot.From).OfType<UploadSlot>()
            .Where(slot => slot.Source is InlineMediaSource or ReplayableStreamMediaSource)
            .ToArray();
        if (description is not null && (slots.Length != 1
            || slots[0].Source is not ReplayableStreamMediaSource || slots[0].Source.Length != description.Length))
        {
            throw new ArgumentException("A description upload requires one validated attachment.", nameof(request));
        }

        if (slots.Any(slot => slot.Source.Length > GetMaximumUploadBytes(slot.Part.Modality))
            || (combinedDocumentBytes is { } combined && slots.Where(slot => slot.Part is FileContent)
                .Sum(slot => slot.Source.Length ?? 0) > combined))
        {
            throw new FilesApiException("The attachments exceed the provider's request size limit.", 413);
        }

        if (slots.Any(slot => slot.Part is VideoContent))
        {
            if (request.Items.OfType<MultimodalToolResult>().Any(result => result.Contents.Any(part => part is VideoContent)))
            {
                throw new NotSupportedException("Responses video references require a user message.");
            }

            if (context().NativeTools is not { } tools || !tools.EnumerateArray().Any(tool =>
                tool.TryGetProperty("type", out var type) && type.ToString() == "video_read"
                && tool.TryGetProperty("execution", out var execution) && execution.ToString() == "server"))
            {
                throw new NotSupportedException("Hosted video requires an enabled video_read native tool with server execution.");
            }
        }

        bool Required(UploadSlot slot) => slot.Source is ReplayableStreamMediaSource || slot.Part is VideoContent
            || slot.Source.Length > ResourceKinds.MaximumAttachmentBytes || files.Policy.ShouldUpload(slot.Source.Length);
        var required = slots.Where(Required).DistinctBy(slot => slot.Part, ReferenceEqualityComparer.Instance).ToArray();
        if (measure is null || maximumRequestBytes is not { } budget || slots.Length == 0)
        {
            return required;
        }

        var inlineBytes = slots.Where(slot => !Required(slot)).Sum(slot =>
        {
            var length = slot.Source.Length!.Value;
            return slot.Mime == "text/plain" ? length : (length + 2) / 3 * 4;
        });
        var placeholder = new string('a', 256);
        if (inlineBytes <= budget && measure(WithReferences(request, required, _ => placeholder), stream) <= budget)
        {
            return required;
        }

        var all = slots.DistinctBy(slot => slot.Part, ReferenceEqualityComparer.Instance).ToArray();
        if (measure(WithReferences(request, all, _ => placeholder), stream) > budget)
        {
            throw new FilesApiException("The model request is too large. Trim older attachments or reduce the input.", 413);
        }

        return all;
    }

    private FileRequestAttachment<UploadedFile>[] Prepare(
        UploadSlot[] slots, IAttachmentContent? description, HashSet<string> owned) =>
        slots.Select(slot =>
        {
            var scope = files.Reuse?.Scope(slot.Mime);
            Task<FileUploadResult<UploadedFile>> Upload(Stream stream, CancellationToken token) =>
                UploadAsync(slot, stream, owned, token);
            return description is null
                ? FileRequestAttachment<UploadedFile>.Upload(() => ((InlineMediaSource)slot.Source).Data, scope, Decode, Upload)
                : FileRequestAttachment<UploadedFile>.Upload(description, scope, Decode, Upload);
        }).ToArray();

    private ValueTask<UploadedFile?> Decode(ImmutableArray<byte> handle, CancellationToken token)
    {
        var id = Encoding.UTF8.GetString(handle.AsSpan());
        return ValueTask.FromResult(files.IsFileId(id) ? new UploadedFile(id, null) : null);
    }

    private async Task<FileUploadResult<UploadedFile>> UploadAsync(
        UploadSlot slot, Stream stream, HashSet<string> owned, CancellationToken token)
    {
        var report = context().ReportAttachmentUpload;
        report?.Invoke(true);
        try
        {
            var uploaded = await files.UploadAsync(stream, slot.Source.Length!.Value,
                slot.Mime, id => owned.Add(id), token);
            return files.Reuse?.Ready(uploaded, uploaded.Id, uploaded.ExpiresAt, () => owned.Remove(uploaded.Id))
                ?? new FileUploadResult<UploadedFile>(uploaded, RemoteExpiresUtc: uploaded.ExpiresAt);
        }
        finally
        {
            report?.Invoke(false);
        }
    }

    private async Task<Exception> ClassifyAsync(ChatProviderException failure, ImmutableArray<UploadedFile> references,
        HashSet<string> owned, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (failure.StatusCode is 400 or 403 or 404)
        {
            for (var index = 0; index < references.Length; index++)
            {
                if (await files.IsMissingOrExpiredAsync(references[index].Id, token).ConfigureAwait(false))
                {
                    await DeleteAsync(owned).ConfigureAwait(false);
                    return new RemoteFileReferenceMissingException(index);
                }
            }
        }

        var message = failure.StatusCode is { } status
            ? FormattableString.Invariant($"The model request with uploaded documents failed (HTTP {status}).")
            : "The model request with uploaded documents failed.";
        // An inference response may echo the request. Preserve retry signals without retaining its text.
        var code = failure.ErrorCode?.ToLowerInvariant() switch
        {
            "context_length_exceeded" or "insufficient_quota" or "usage_not_included" or "invalid_prompt"
                or "rate_limit_error" or "rate_limit_exceeded" or "too_many_requests"
                or "overloaded_error" or "server_error" or "internal_error" or "api_error" => failure.ErrorCode,
            _ => null
        };
        var transportFailure = failure.InnerException is HttpRequestException or IOException or SocketException
            or TimeoutException or TaskCanceledException ? failure.InnerException : null;
        return new FilesApiException(message, failure.StatusCode, failure.RetryAfter, code, transportFailure);
    }

    private async Task DeleteAsync(HashSet<string> owned)
    {
        var deletions = owned.Select(files.DeleteAsync).ToArray();
        owned.Clear();
        await Task.WhenAll(deletions);
    }

    private static MultimodalChatRequest WithReferences(
        MultimodalChatRequest request, UploadSlot[] slots, Func<int, string> fileId)
    {
        if (slots.Length == 0)
        {
            return request;
        }

        var references = new Dictionary<MultimodalContent, MultimodalContent>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < slots.Length; index++)
        {
            references.Add(slots[index].Part, slots[index].WithId(fileId(index)));
        }

        MultimodalContent Replace(MultimodalContent part) => references.GetValueOrDefault(part, part);

        var items = request.Items.Select(item => item switch
        {
            MultimodalMessage message when message.Contents.Any(references.ContainsKey) =>
                new MultimodalMessage(message.Role, message.Contents.Select(Replace)),
            MultimodalToolResult result when result.Contents.Any(references.ContainsKey) =>
                new MultimodalToolResult(result.CallId, result.Contents.Select(Replace), result.Status),
            _ => item
        });
        return new MultimodalChatRequest(items, request.Tools, request.Reasoning, request.JsonOutput);
    }

    private static IReadOnlyList<MultimodalContent> Parts(MultimodalChatItem item) => item switch
    {
        MultimodalMessage message => message.Contents,
        MultimodalToolResult result => result.Contents,
        _ => []
    };

    public void Dispose()
    {
        (model as IDisposable)?.Dispose();
        files.Dispose();
    }
}
