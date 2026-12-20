using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Reasoning;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Files.Interfaces;

namespace CrystalCode.Engine.Tools.Resources;

/// <summary>
/// Asks a separate description model to describe one media block. The side
/// request carries no tools and is not part of the session transcript.
/// </summary>
public sealed class ResourceDescriber
{
    private readonly Func<IStreamingMultimodalChatClient> _client;
    private readonly string _systemText;
    private readonly Func<string?, string> _userText;
    private readonly ReasoningOptions? _reasoning;

    /// <param name="userText">Builds the user message text from the optional question.</param>
    public ResourceDescriber(
        Func<IStreamingMultimodalChatClient> client,
        string systemText,
        ReasoningOptions? reasoning,
        Func<string?, string> userText)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(systemText);
        ArgumentNullException.ThrowIfNull(userText);
        _client = client;
        _systemText = systemText.Trim();
        _reasoning = reasoning;
        _userText = userText;
    }

    public async Task<string> DescribeAsync(
        MultimodalContent resource,
        string? question,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        cancellationToken.ThrowIfCancellationRequested();
        var response = await _client().CompleteAsync(CreateRequest(resource, question), cancellationToken);
        return ReadDescription(response);
    }

    internal async Task<string> DescribeFileAsync(
        ResourceKind kind,
        string fullPath,
        string? question,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var prepared = await PrepareFileAsync(kind, fullPath, cancellationToken);
        using var snapshot = prepared.Snapshot;
        cancellationToken.ThrowIfCancellationRequested();
        var client = prepared.Upload ?? _client();
        var request = CreateRequest(prepared.Resource, question);
        var response = client switch
        {
            IMultimodalFileUploadClient upload when snapshot is not null =>
                await upload.CompleteWithUploadAsync(request, snapshot, cancellationToken),
            IMultimodalFileUploadClient upload when prepared.InlineBytes is { } bytes =>
                await upload.CompleteWithInlineFileAsync(request,
                    () => new StoredAttachmentContent(bytes, SHA256.HashData(bytes).ToImmutableArray()),
                    cancellationToken),
            _ => await client.CompleteAsync(request, cancellationToken)
        };
        return ReadDescription(response);
    }

    private async Task<(MultimodalContent Resource, byte[]? InlineBytes,
        IMultimodalFileUploadClient? Upload, AttachmentSnapshot? Snapshot)> PrepareFileAsync(
        ResourceKind kind, string fullPath, CancellationToken cancellationToken)
    {
        AttachmentSnapshot? snapshot = null;
        try
        {
            // Images stay within the host limit. The ordinary multimodal client selects inline or hosted input.
            var allowsUpload = kind != ResourceKind.Image;
            await using var stream = ResourceFile.Open(fullPath);
            var length = stream.Length;
            var fileName = Path.GetFileName(fullPath);
            if (length <= ResourceFile.MaximumBytes)
            {
                var inline = await ResourceFile.ReadInlineAsync(kind, stream, (int)length, fileName, cancellationToken);
                return (inline.Resource, allowsUpload ? inline.Bytes : null, null, null);
            }

            var word = ResourceKinds.Word(kind);
            if (!allowsUpload || _client() is not IMultimodalFileUploadClient upload
                || upload.GetMaximumUploadBytes(ResourceKinds.Modality(kind)) is not long maximum
                || maximum <= ResourceFile.MaximumBytes)
            {
                throw new ResourceInputException($"The {word} file exceeds the 20 MiB host limit.");
            }

            if (length > maximum)
            {
                throw new ResourceInputException(FormattableString.Invariant(
                    $"The {word} file exceeds the selected model's upload limit of {maximum} bytes."));
            }

            try
            {
                snapshot = await AttachmentSnapshot.CreateAsync(stream, maximum, cancellationToken);
            }
            catch (InvalidDataException)
            {
                throw ResourceFile.Changed(kind);
            }

            if (snapshot.Length != length)
            {
                throw ResourceFile.Changed(kind);
            }

            var resource = await ResourceFile.ReadUploadAsync(kind, snapshot, fileName, cancellationToken);
            return (resource, null, upload, snapshot);
        }
        catch (Exception exception) when (kind == ResourceKind.Image
            && exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new ResourceInputException(exception.Message);
        }
        catch
        {
            snapshot?.Dispose();
            throw;
        }
    }

    private MultimodalChatRequest CreateRequest(MultimodalContent resource, string? question) => new(
        [
            new MultimodalMessage(MultimodalChatRole.System, [new TextContent(_systemText)]),
            new MultimodalMessage(MultimodalChatRole.User, [new TextContent(_userText(question)), resource])
        ],
        reasoning: _reasoning);

    private static string ReadDescription(MultimodalChatResponse response)
    {
        var builder = new StringBuilder();
        foreach (var item in response.Candidates[0].Items)
        {
            if (item is not MultimodalMessage message
                || message.Role != MultimodalChatRole.Assistant)
            {
                continue;
            }

            foreach (var content in message.Contents)
            {
                if (content is not TextContent { Text.Length: > 0 } text)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append(text.Text);
            }
        }

        return builder.ToString();
    }
}
