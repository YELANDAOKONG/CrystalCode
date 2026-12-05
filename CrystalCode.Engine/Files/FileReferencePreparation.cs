using System.Collections.Immutable;

using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Storage.Files;

namespace CrystalCode.Engine.Files;

/// <summary>Resolves a ready provider reference before sending a model request.</summary>
internal sealed class FileReferencePreparation(RemoteFileReferenceStore store, TimeProvider? clock = null)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LeaseRenewalInterval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CachePollInterval = TimeSpan.FromMilliseconds(250);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <param name="content">Authorized, stable bytes whose format has already been checked.</param>
    /// <param name="scope">A trusted persistence scope, or null to bypass persistent reuse.</param>
    /// <param name="decode">Reconstructs a reference for this request, or returns null for an invalid entry.</param>
    /// <param name="upload">Consumes the stream and returns only once the reference is ready.</param>
    public async Task<PreparedFileReference<T>> PrepareAsync<T>(
        IAttachmentContent content,
        FileReferenceScope? scope,
        Func<ImmutableArray<byte>, CancellationToken, ValueTask<T?>> decode,
        Func<Stream, CancellationToken, Task<FileUploadResult<T>>> upload,
        CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentNullException.ThrowIfNull(upload);
        cancellationToken.ThrowIfCancellationRequested();
        if (scope is null)
        {
            await using var stream = content.OpenRead();
            var uploaded = await upload(stream, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            CheckExpiration(uploaded.RemoteExpiresUtc);
            return new PreparedFileReference<T>(uploaded.Reference);
        }

        var key = new RemoteFileKey(
            RemoteFileHashAlgorithm.Sha256, content.ContentHash,
            scope.Adapter, scope.Endpoint, scope.AuthorizationScope, scope.UploadProfile);
        while (true)
        {
            var cached = await store.FindAsync(key, cancellationToken);
            if (cached is not null)
            {
                var reference = await decode(cached.Handle, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (reference is not null && cached.ReuseUntilUtc > _clock.GetUtcNow())
                {
                    return new PreparedFileReference<T>(reference, key, cached.EntryToken);
                }

                await store.InvalidateAsync(key, cached.EntryToken, cancellationToken);
                continue;
            }

            var lease = await store.TryAcquireAsync(key, LeaseDuration, cancellationToken);
            if (lease is not null)
            {
                return await UploadAsync(content, lease, upload, cancellationToken);
            }

            await Task.Delay(CachePollInterval, _clock, cancellationToken);
        }
    }

    /// <summary>Prepares every attachment before sending and allows one replay for a known missing reference.</summary>
    /// <param name="prepare">Attachment preparations in wire order. A preparation may also supply inline content.</param>
    /// <param name="send">Sends a complete request. A retryable failure must occur before any response is exposed.</param>
    /// <param name="missingReferenceIndex">Identifies the rejected remote attachment, or returns null for other failures.</param>
    public async Task<TResult> SendAsync<TFile, TResult>(
        IReadOnlyList<Func<CancellationToken, Task<PreparedFileReference<TFile>>>> prepare,
        Func<ImmutableArray<TFile>, CancellationToken, Task<TResult>> send,
        Func<Exception, int?> missingReferenceIndex,
        CancellationToken cancellationToken = default) where TFile : class
    {
        ArgumentNullException.ThrowIfNull(prepare);
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(missingReferenceIndex);
        var replayed = false;
        while (true)
        {
            var attachments = await PrepareAllAsync(prepare, cancellationToken);
            try
            {
                return await SendPreparedAsync(attachments, send, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (missingReferenceIndex(exception) is not { } index || (uint)index >= (uint)attachments.Length)
                {
                    throw;
                }

                await InvalidateAsync(attachments[index], cancellationToken);
                if (replayed)
                {
                    throw;
                }

                replayed = true;
            }
        }
    }

    public async Task<bool> InvalidateAsync<T>(
        PreparedFileReference<T> prepared,
        CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(prepared);
        return prepared.CacheKey is { } key && prepared.EntryToken is { } token
            && await store.InvalidateAsync(key, token, cancellationToken);
    }

    private static async Task<ImmutableArray<PreparedFileReference<T>>> PrepareAllAsync<T>(
        IReadOnlyList<Func<CancellationToken, Task<PreparedFileReference<T>>>> prepare,
        CancellationToken cancellationToken) where T : class
    {
        var attachments = ImmutableArray.CreateBuilder<PreparedFileReference<T>>(prepare.Count);
        foreach (var attachment in prepare)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attachments.Add(await attachment(cancellationToken));
        }

        return attachments.MoveToImmutable();
    }

    private static Task<TResult> SendPreparedAsync<TFile, TResult>(
        ImmutableArray<PreparedFileReference<TFile>> attachments,
        Func<ImmutableArray<TFile>, CancellationToken, Task<TResult>> send,
        CancellationToken cancellationToken) where TFile : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        return send(attachments.Select(attachment => attachment.Reference).ToImmutableArray(), cancellationToken);
    }

    private async Task<PreparedFileReference<T>> UploadAsync<T>(
        IAttachmentContent content,
        RemoteFileUploadLease lease,
        Func<Stream, CancellationToken, Task<FileUploadResult<T>>> upload,
        CancellationToken cancellationToken) where T : class
    {
        var published = false;
        try
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var renewals = RenewLeaseAsync(lease, lifetime);
            FileUploadResult<T> uploaded;
            try
            {
                await using var stream = content.OpenRead();
                uploaded = await upload(stream, lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
            }
            finally
            {
                try
                {
                    await lifetime.CancelAsync();
                }
                finally
                {
                    await renewals;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            CheckExpiration(uploaded.RemoteExpiresUtc);
            if (uploaded.CacheHandle.IsDefaultOrEmpty
                || uploaded.ReuseUntilUtc is not { } reuseUntil
                || reuseUntil <= _clock.GetUtcNow())
            {
                return new PreparedFileReference<T>(uploaded.Reference);
            }

            var stored = await store.TryPublishAsync(
                lease, content.Length, uploaded.CacheHandle, uploaded.RemoteExpiresUtc, reuseUntil, cancellationToken);
            published = stored is not null;
            return new PreparedFileReference<T>(uploaded.Reference, published ? lease.Key : null, stored?.EntryToken);
        }
        finally
        {
            if (!published)
            {
                // Release even when the caller has cancelled, so the next request can make progress.
                await store.ReleaseAsync(lease, CancellationToken.None);
            }
        }
    }

    private void CheckExpiration(DateTimeOffset? expiresUtc)
    {
        if (expiresUtc is { } expiration && expiration <= _clock.GetUtcNow())
        {
            throw new IOException("The uploaded file reference has already expired.");
        }
    }

    private async Task RenewLeaseAsync(RemoteFileUploadLease lease, CancellationTokenSource lifetime)
    {
        try
        {
            while (true)
            {
                await Task.Delay(LeaseRenewalInterval, _clock, lifetime.Token);
                if (!await store.TryRenewAsync(lease, LeaseDuration, lifetime.Token))
                {
                    throw new IOException("The remote file upload lease was lost.");
                }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch
        {
            await lifetime.CancelAsync();
            throw;
        }
    }
}
