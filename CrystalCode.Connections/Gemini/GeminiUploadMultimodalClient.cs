using System.Collections.Immutable;
using System.Runtime.CompilerServices;

using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

using CrystalCode.Connections.Files;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Providers.Gemini;

namespace CrystalCode.Connections.Gemini;

/// <summary>Prepares and owns Files API uploads for Gemini chat and description requests.</summary>
internal sealed class GeminiUploadMultimodalClient(
    GeminiMultimodalProvider model,
    GeminiFilesClient files,
    MultimodalFileRequests requests,
    HttpClient transport,
    HttpClient filesTransport,
    int inlineRequestLimit = GeminiUploadMultimodalClient.DefaultInlineRequestLimit,
    Func<Action<bool>?>? reportUpload = null,
    FileReusePolicy? reuse = null,
    FileUploadPolicy policy = default)
    : IStreamingMultimodalChatClient, IMultimodalFileUploadClient, IDisposable
{
    // Gemini accepts up to 100 MB of inline data per request. The limit applies to the whole request,
    // so the measured JSON body (base64, prompts, request overrides) is compared with it, not the file size.
    internal const int DefaultInlineRequestLimit = GeminiMultimodalProvider.InlineRequestLimit;
    private const long MediaLimit = 2_000_000_000;
    private const long DocumentLimit = 50_000_000;

    public MultimodalChatCapabilities Capabilities => model.Capabilities;

    public long? GetMaximumUploadBytes(ContentModality modality) => modality.Value switch
    {
        "image" => Engine.Configuration.ResourceKinds.MaximumAttachmentBytes,
        "audio" or "video" => MediaLimit,
        "file" => DocumentLimit,
        _ => null
    };

    public long? GetMaximumSessionUploadBytes(ContentModality modality) => GetMaximumUploadBytes(modality);

    public async Task<MultimodalChatResponse> CompleteAsync(
        MultimodalChatRequest request, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plan = new GeminiSessionFileRequest(request, model, inlineRequestLimit, stream: false, policy);
        var uploaded = new List<GeminiUploadedFile>();
        try
        {
            return await requests.CompleteAsync(SessionUploads(plan, uploaded), async (references, token) =>
            {
                try
                {
                    return await model.CompleteAsync(plan.WithReferences(references), token);
                }
                catch (GeminiException exception) when (!references.IsEmpty)
                {
                    throw await ClassifySendFailureAsync(exception, references, uploaded, token);
                }
            }, cancellationToken);
        }
        finally
        {
            await DeleteAllAsync(uploaded);
        }
    }

    public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var plan = new GeminiSessionFileRequest(request, model, inlineRequestLimit, stream: true, policy);
        var uploaded = new List<GeminiUploadedFile>();
        try
        {
            await foreach (var item in requests.StreamAsync(SessionUploads(plan, uploaded), StreamPreparedAsync, cancellationToken))
            {
                yield return item;
            }
        }
        finally
        {
            await DeleteAllAsync(uploaded);
        }

        async IAsyncEnumerable<MultimodalChatStreamEvent> StreamPreparedAsync(
            ImmutableArray<GeminiUploadedFile> references, [EnumeratorCancellation] CancellationToken token)
        {
            await using var stream = model.StreamAsync(plan.WithReferences(references), token).GetAsyncEnumerator(token);
            while (await MoveNextAsync())
            {
                yield return stream.Current;
            }

            async ValueTask<bool> MoveNextAsync()
            {
                try
                {
                    return await stream.MoveNextAsync();
                }
                catch (GeminiException exception) when (!references.IsEmpty)
                {
                    throw await ClassifySendFailureAsync(exception, references, uploaded, token);
                }
            }
        }
    }

    private FileRequestAttachment<GeminiUploadedFile>[] SessionUploads(
        GeminiSessionFileRequest plan, List<GeminiUploadedFile> uploaded) =>
        plan.Uploads.Select(slot => FileRequestAttachment<GeminiUploadedFile>.Upload(() => slot.Source.Data,
            reuse?.Scope(slot.MimeType.Value), GeminiFilesClient.Decode,
            (stream, token) => UploadAsync(stream, slot.Source.Length!.Value, slot.MimeType, uploaded, token))).ToArray();

    public async Task<MultimodalChatResponse> CompleteWithInlineFileAsync(
        MultimodalChatRequest request,
        Func<IAttachmentContent> getContent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(getContent);
        if (request.Items.LastOrDefault() is not MultimodalMessage user
            || !user.Contents.Any(static part => part is
                AudioContent { Audio.Source: InlineMediaSource } or VideoContent { Video.Source: InlineMediaSource }
                or FileContent { File.Source: InlineMediaSource }))
        {
            return await model.CompleteAsync(request, cancellationToken);
        }

        if (user.Contents.Any(part => part switch
            {
                AudioContent audio => policy.ShouldUpload(audio.Audio.Source.Length),
                VideoContent video => policy.ShouldUpload(video.Video.Source.Length),
                FileContent file => policy.ShouldUpload(file.File.Source.Length),
                _ => false
            }))
        {
            return await CompleteDescriptionAsync(request, getContent(), tryInline: false, cancellationToken);
        }

        var response = await model.CompleteIfRequestFitsAsync(request, inlineRequestLimit, cancellationToken);
        if (response is not null)
        {
            return response;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await CompleteDescriptionAsync(request, getContent(), tryInline: false, cancellationToken);
    }

    public Task<MultimodalChatResponse> CompleteWithUploadAsync(
        MultimodalChatRequest request,
        IAttachmentContent content,
        CancellationToken cancellationToken = default) =>
        CompleteDescriptionAsync(request, content, tryInline: true, cancellationToken);

    private Task<MultimodalChatResponse> CompleteDescriptionAsync(
        MultimodalChatRequest request,
        IAttachmentContent content,
        bool tryInline,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(content);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Items.LastOrDefault() is not MultimodalMessage { Role: var role } user
            || role != MultimodalChatRole.User)
        {
            throw new ArgumentException("Gemini file descriptions require a final user message.", nameof(request));
        }

        var blocks = user.Contents.ToArray();
        var slot = Array.FindIndex(blocks, IsUploadMedia);
        if (slot < 0 || Array.FindIndex(blocks, slot + 1, IsUploadMedia) >= 0)
        {
            throw new ArgumentException("Gemini file descriptions require one local attachment.", nameof(request));
        }

        var media = blocks[slot];
        if (GetMaximumUploadBytes(media.Modality) is not { } maximum || content.Length <= 0 || content.Length > maximum)
        {
            throw new ArgumentException("The attachment size is outside the Gemini upload limit.", nameof(content));
        }

        var mime = UploadMimeType(media);
        return tryInline && !policy.ShouldUpload(content.Length) && Base64Length(content.Length) <= inlineRequestLimit
            ? CompleteInlineOrUploadAsync()
            : UploadAndCompleteAsync();

        async Task<MultimodalChatResponse> CompleteInlineOrUploadAsync()
        {
            // The file is over the host's inline limit but may fit Gemini's. Only the measured body,
            // with the prompt and request overrides, decides.
            var bytes = new byte[content.Length];
            await using (var stream = content.OpenRead())
            {
                await stream.ReadExactlyAsync(bytes, cancellationToken);
            }

            var inlineBlocks = (MultimodalContent[])blocks.Clone();
            inlineBlocks[slot] = WithReference(media, new InlineMediaSource(bytes), mime);
            var inlineItems = request.Items.ToArray();
            inlineItems[^1] = new MultimodalMessage(user.Role, inlineBlocks);
            var inline = new MultimodalChatRequest(inlineItems, request.Tools, request.Reasoning, request.JsonOutput);
            return await model.CompleteIfRequestFitsAsync(inline, inlineRequestLimit, cancellationToken)
                ?? await UploadAndCompleteAsync();
        }

        async Task<MultimodalChatResponse> UploadAndCompleteAsync()
        {
            var uploaded = new List<GeminiUploadedFile>();
            var attachment = FileRequestAttachment<GeminiUploadedFile>.Upload(
                content, reuse?.Scope(mime.Value), GeminiFilesClient.Decode,
                upload: (stream, token) => UploadAsync(stream, content.Length, mime, uploaded, token));
            try
            {
                return await requests.CompleteAsync([attachment],
                    (references, token) => SendAsync(references, uploaded, token), cancellationToken);
            }
            finally
            {
                await DeleteAllAsync(uploaded);
            }
        }

        async Task<MultimodalChatResponse> SendAsync(
            ImmutableArray<GeminiUploadedFile> references, List<GeminiUploadedFile> uploaded, CancellationToken token)
        {
            var file = references[0];
            blocks[slot] = WithReference(media, new UriMediaSource(file.Uri, content.Length, file.ExpiresAt), mime);
            var items = request.Items.ToArray();
            items[^1] = new MultimodalMessage(user.Role, blocks);
            var prepared = new MultimodalChatRequest(items, request.Tools, request.Reasoning, request.JsonOutput);
            try
            {
                return await model.CompleteAsync(prepared, token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("The Gemini description request timed out.");
            }
            catch (GeminiException exception)
            {
                throw await ClassifySendFailureAsync(exception, references, uploaded, token, description: true);
            }
        }
    }

    private static long Base64Length(long length) => (length + 2) / 3 * 4;

    private async Task<FileUploadResult<GeminiUploadedFile>> UploadAsync(Stream stream, long length, MediaMimeType mime,
        List<GeminiUploadedFile> uploaded, CancellationToken token)
    {
        var report = reportUpload?.Invoke();
        report?.Invoke(true);
        try
        {
            var file = await files.UploadAsync(stream, length, mime.Value, token);
            uploaded.Add(file);
            return reuse?.Ready(file, file.Uri.AbsolutePath, file.ExpiresAt, () => uploaded.Remove(file))
                ?? new FileUploadResult<GeminiUploadedFile>(file, RemoteExpiresUtc: file.ExpiresAt);
        }
        finally
        {
            report?.Invoke(false);
        }
    }

    private async Task<Exception> ClassifySendFailureAsync(GeminiException exception,
        ImmutableArray<GeminiUploadedFile> references, List<GeminiUploadedFile> uploaded,
        CancellationToken token, bool description = false)
    {
        token.ThrowIfCancellationRequested();
        if (exception.StatusCode is 403 or 404)
        {
            for (var index = 0; index < references.Length; index++)
            {
                var file = references[index];
                if (await ConfirmMissingAsync(file.Name, token))
                {
                    // Release the rejected attempt's uploads before a possible replay.
                    await DeleteAllAsync(uploaded);
                    return new RemoteFileReferenceMissingException(index);
                }
            }
        }

        // The provider can echo the reference or request body.
        var subject = description ? "Gemini description request" : "Gemini request";
        var message = exception.StatusCode is { } status
            ? FormattableString.Invariant($"{subject} failed (HTTP {status}).")
            : $"{subject} failed.";
        return new GeminiException(message, exception.StatusCode, retryAfter: exception.RetryAfter);
    }

    private async Task DeleteAllAsync(List<GeminiUploadedFile> uploaded)
    {
        var deletions = uploaded.Select(file => DeleteQuietlyAsync(file.Name)).ToArray();
        uploaded.Clear();
        await Task.WhenAll(deletions);
    }

    public void Dispose()
    {
        model.Dispose();
        transport.Dispose();
        filesTransport.Dispose();
    }

    private async Task DeleteQuietlyAsync(string name)
    {
        try
        {
            await files.DeleteAsync(name, CancellationToken.None);
        }
        catch (Exception)
        {
            // Best effort: the file expires on its own, and cleanup must not replace the request outcome.
        }
    }

    private async Task<bool> ConfirmMissingAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            return await files.IsMissingAsync(name, cancellationToken);
        }
        catch (Exception exception) when (exception is GeminiException or HttpRequestException
            or IOException or TimeoutException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static bool IsUploadMedia(MultimodalContent block) => block switch
    {
        AudioContent audio => audio.Audio.Source is ReplayableStreamMediaSource or InlineMediaSource,
        VideoContent video => video.Video.Source is ReplayableStreamMediaSource or InlineMediaSource,
        FileContent file => file.File.Source is ReplayableStreamMediaSource or InlineMediaSource,
        _ => false
    };

    internal static MediaMimeType UploadMimeType(MultimodalContent block) => block switch
    {
        ImageContent image => image.Image.MimeType,
        AudioContent audio => audio.Audio.MimeType,
        VideoContent { Video.MimeType.Value: "video/mov" } => new MediaMimeType("video/quicktime"),
        VideoContent video => video.Video.MimeType,
        FileContent file => file.File.MimeType,
        _ => throw new ArgumentException("Gemini cannot upload this type of media.", nameof(block))
    };

    internal static MultimodalContent WithReference(MultimodalContent block, MediaSource source, MediaMimeType mime) => block switch
    {
        ImageContent image => new ImageContent(new ImageMedia(source, mime)),
        AudioContent audio => new AudioContent(new AudioMedia(
            source, mime, audio.Audio.Codec, audio.Audio.Duration, audio.Audio.SampleRate, audio.Audio.ChannelCount)),
        VideoContent video => new VideoContent(new VideoMedia(
            source, mime, video.Video.Codec, video.Video.PixelSize, video.Video.Duration, video.Video.FrameRate, video.Video.AudioPresence)),
        FileContent file => new FileContent(new FileMedia(source, mime, file.File.FileName)),
        _ => throw new ArgumentException("Gemini cannot upload this type of media.", nameof(block))
    };
}
