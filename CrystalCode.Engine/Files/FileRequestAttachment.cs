using System.Collections.Immutable;
using System.Security.Cryptography;

using CrystalCode.Engine.Files.Interfaces;

namespace CrystalCode.Engine.Files;

/// <summary>One ordered, provider-encoded attachment slot for a model request.</summary>
public sealed class FileRequestAttachment<T> where T : class
{
    private readonly Func<FileReferencePreparation, CancellationToken, Task<PreparedFileReference<T>>> _prepare;

    private FileRequestAttachment(Func<FileReferencePreparation, CancellationToken, Task<PreparedFileReference<T>>> prepare)
    {
        _prepare = prepare;
    }

    public static FileRequestAttachment<T> Inline(T encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        return new FileRequestAttachment<T>((_, _) => Task.FromResult(new PreparedFileReference<T>(encoded)));
    }

    /// <summary>Uploads a request slot from validated, stable inline bytes acquired only during preparation.</summary>
    public static FileRequestAttachment<T> Upload(
        Func<ReadOnlyMemory<byte>> getBytes,
        Func<Stream, CancellationToken, Task<FileUploadResult<T>>> upload)
    {
        return Upload(getBytes, null, static (_, _) => ValueTask.FromResult<T?>(null), upload);
    }

    public static FileRequestAttachment<T> Upload(
        Func<ReadOnlyMemory<byte>> getBytes,
        FileReferenceScope? scope,
        Func<ImmutableArray<byte>, CancellationToken, ValueTask<T?>> decode,
        Func<Stream, CancellationToken, Task<FileUploadResult<T>>> upload)
    {
        ArgumentNullException.ThrowIfNull(getBytes);
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentNullException.ThrowIfNull(upload);
        return new FileRequestAttachment<T>((preparation, token) =>
        {
            token.ThrowIfCancellationRequested();
            var bytes = getBytes();
            var content = new StoredAttachmentContent(bytes, SHA256.HashData(bytes.Span).ToImmutableArray());
            return preparation.PrepareAsync(content, scope, decode, upload, token);
        });
    }

    /// <summary>Uses authorized, validated content and a provider upload that returns a ready reference.</summary>
    /// <param name="content">A source that stays readable for the request and any replay.</param>
    /// <param name="scope">The trusted persistence scope. Leave null when it is unknown.</param>
    /// <param name="decode">Reconstructs the wire reference from a cache handle. Return null for an unreadable handle.</param>
    /// <param name="upload">Uploads the input stream and returns a ready reference.</param>
    public static FileRequestAttachment<T> Upload(
        IAttachmentContent content,
        FileReferenceScope? scope,
        Func<ImmutableArray<byte>, CancellationToken, ValueTask<T?>> decode,
        Func<Stream, CancellationToken, Task<FileUploadResult<T>>> upload)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentNullException.ThrowIfNull(upload);
        return new FileRequestAttachment<T>((preparation, token) => preparation.PrepareAsync(content, scope, decode, upload, token));
    }

    internal Task<PreparedFileReference<T>> PrepareAsync(FileReferencePreparation preparation, CancellationToken token) =>
        _prepare(preparation, token);
}
