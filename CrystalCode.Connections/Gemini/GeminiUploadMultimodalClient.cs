using System.Collections.Immutable;

using Crystal;
using Crystal.Media;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Files;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Providers.Gemini;

namespace CrystalCode.Connections.Gemini;

/// <summary>Prepares one description attachment before handing the request to the Gemini chat adapter.</summary>
internal sealed class GeminiUploadMultimodalClient(
    GeminiMultimodalProvider model,
    GeminiFilesClient files,
    MultimodalFileRequests requests,
    HttpClient transport,
    HttpClient filesTransport) : IStreamingMultimodalChatClient, IMultimodalFileUploadClient, IDisposable
{
    private const int InlineMediaRequestLimit = 20_000_000;
    private const long MediaLimit = 2_000_000_000;
    private const long DocumentLimit = 50_000_000;

    public MultimodalChatCapabilities Capabilities => model.Capabilities;

    public long? GetMaximumUploadBytes(ContentModality modality) => modality.Value switch
    {
        "audio" or "video" => MediaLimit,
        "file" => DocumentLimit,
        _ => null
    };

    public Task<MultimodalChatResponse> CompleteAsync(
        MultimodalChatRequest request, CancellationToken cancellationToken = default) =>
        model.CompleteAsync(request, cancellationToken);

    public IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request, CancellationToken cancellationToken = default) =>
        model.StreamAsync(request, cancellationToken);

    public async Task<MultimodalChatResponse> CompleteWithInlineFileAsync(
        MultimodalChatRequest request,
        Func<IAttachmentContent> getContent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(getContent);
        if (request.Items.LastOrDefault() is not MultimodalMessage user
            || !user.Contents.Any(static part => part is
                AudioContent { Audio.Source: InlineMediaSource } or VideoContent { Video.Source: InlineMediaSource }))
        {
            return await model.CompleteAsync(request, cancellationToken);
        }

        var response = await model.CompleteIfRequestFitsAsync(request, InlineMediaRequestLimit, cancellationToken);
        if (response is not null)
        {
            return response;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await CompleteWithUploadAsync(request, getContent(), cancellationToken);
    }

    public Task<MultimodalChatResponse> CompleteWithUploadAsync(
        MultimodalChatRequest request,
        IAttachmentContent content,
        CancellationToken cancellationToken = default)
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
        var attachment = FileRequestAttachment<GeminiUploadedFile>.Upload(
            content, scope: null, decode: static (_, _) => ValueTask.FromResult<GeminiUploadedFile?>(null),
            upload: async (stream, token) =>
            {
                var file = await files.UploadAsync(stream, content.Length, mime.Value, token);
                return new FileUploadResult<GeminiUploadedFile>(file, RemoteExpiresUtc: file.ExpiresAt);
            });
        return requests.CompleteAsync([attachment], SendAsync, cancellationToken);

        async Task<MultimodalChatResponse> SendAsync(ImmutableArray<GeminiUploadedFile> references, CancellationToken token)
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
                token.ThrowIfCancellationRequested();
                // Gemini reports a deleted or expired file as 403 as often as 404, so the metadata lookup decides.
                if (exception.StatusCode is 403 or 404 && await ConfirmMissingAsync(file.Name, token))
                {
                    throw new RemoteFileReferenceMissingException(0);
                }

                // Gemini may echo the uploaded reference or request body in an error.
                var message = exception.StatusCode is { } status
                    ? FormattableString.Invariant($"Gemini description request failed (HTTP {status}).")
                    : "Gemini description request failed.";
                throw new GeminiException(message, exception.StatusCode, retryAfter: exception.RetryAfter);
            }
            finally
            {
                // Without a persistence scope this reference serves only this request, so do not
                // leave it in the project's Files API quota until it expires.
                await DeleteQuietlyAsync(file.Name);
            }
        }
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
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    private static bool IsUploadMedia(MultimodalContent block) => block switch
    {
        AudioContent audio => audio.Audio.Source is ReplayableStreamMediaSource or InlineMediaSource,
        VideoContent video => video.Video.Source is ReplayableStreamMediaSource or InlineMediaSource,
        FileContent file => file.File.Source is ReplayableStreamMediaSource,
        _ => false
    };

    private static MediaMimeType UploadMimeType(MultimodalContent block) => block switch
    {
        AudioContent audio => audio.Audio.MimeType,
        VideoContent { Video.MimeType.Value: "video/mov" } => new MediaMimeType("video/quicktime"),
        VideoContent video => video.Video.MimeType,
        FileContent file => file.File.MimeType,
        _ => throw new ArgumentException("Gemini cannot upload this type of media.", nameof(block))
    };

    private static MultimodalContent WithReference(MultimodalContent block, UriMediaSource source, MediaMimeType mime) => block switch
    {
        AudioContent audio => new AudioContent(new AudioMedia(
            source, mime, audio.Audio.Codec, audio.Audio.Duration, audio.Audio.SampleRate, audio.Audio.ChannelCount)),
        VideoContent video => new VideoContent(new VideoMedia(
            source, mime, video.Video.Codec, video.Video.PixelSize, video.Video.Duration, video.Video.FrameRate, video.Video.AudioPresence)),
        FileContent file => new FileContent(new FileMedia(source, mime, file.File.FileName)),
        _ => throw new ArgumentException("Gemini cannot upload this type of media.", nameof(block))
    };
}
