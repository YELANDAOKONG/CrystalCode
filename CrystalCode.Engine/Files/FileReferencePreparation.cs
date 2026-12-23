using System.Collections.Immutable;
using System.Runtime.CompilerServices;

using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Storage.Files;

namespace CrystalCode.Engine.Files;

/// <summary>Resolves a ready provider reference before sending a model request.</summary>
internal sealed class FileReferencePreparation(
    Func<CancellationToken, Task<RemoteFileReferenceStore>> openStore,
    TimeProvider? clock = null,
    Action<int, int>? reportUploads = null)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LeaseRenewalInterval = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CachePollInterval = TimeSpan.FromMilliseconds(250);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public FileReferencePreparation(RemoteFileReferenceStore store, TimeProvider? clock = null)
        : this(_ => Task.FromResult(store), clock)
    {
    }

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
            return new PreparedFileReference<T>(uploaded.Reference, IsRemote: true, RemoteExpiresUtc: uploaded.RemoteExpiresUtc);
        }

        var store = await openStore(cancellationToken);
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
                    return new PreparedFileReference<T>(
                        reference, key, cached.EntryToken, IsRemote: true, RemoteExpiresUtc: cached.RemoteExpiresUtc,
                        Reused: true);
                }

                await store.InvalidateAsync(key, cached.EntryToken, cancellationToken);
                continue;
            }

            var lease = await store.TryAcquireAsync(key, LeaseDuration, cancellationToken);
            if (lease is not null)
            {
                return await UploadAsync(store, content, lease, upload, cancellationToken);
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
            ReportUploads(attachments);
            try
            {
                return await SendPreparedAsync(attachments, send, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                if (!await InvalidateRejectedReferenceAsync(exception, attachments, missingReferenceIndex, cancellationToken)
                    || replayed)
                {
                    throw;
                }

                replayed = true;
            }
        }
    }

    public async IAsyncEnumerable<TEvent> StreamAsync<TFile, TEvent>(
        IReadOnlyList<Func<CancellationToken, Task<PreparedFileReference<TFile>>>> prepare,
        Func<ImmutableArray<TFile>, CancellationToken, IAsyncEnumerable<TEvent>> send,
        Func<Exception, int?> missingReferenceIndex,
        [EnumeratorCancellation] CancellationToken cancellationToken = default) where TFile : class
    {
        ArgumentNullException.ThrowIfNull(prepare);
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(missingReferenceIndex);
        var replayed = false;
        while (true)
        {
            var attachments = await PrepareAllAsync(prepare, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            ReportUploads(attachments);
            IAsyncEnumerator<TEvent>? enumerator = null;
            (bool HasEvent, TEvent Event) next;
            try
            {
                enumerator = send(References(attachments), cancellationToken).GetAsyncEnumerator(cancellationToken);
                next = await ReadNextAsync(enumerator, cancellationToken);
            }
            catch (Exception exception)
            {
                if (enumerator is not null)
                {
                    await DisposeFailedStreamAsync(enumerator);
                }

                if (exception is OperationCanceledException
                    || !await InvalidateRejectedReferenceAsync(exception, attachments, missingReferenceIndex, cancellationToken)
                    || replayed)
                {
                    throw;
                }

                replayed = true;
                continue;
            }

            var failed = false;
            try
            {
                while (next.HasEvent)
                {
                    yield return next.Event;
                    try
                    {
                        next = await ReadNextAsync(enumerator, cancellationToken);
                    }
                    catch (Exception exception)
                    {
                        failed = true;
                        if (exception is not OperationCanceledException)
                        {
                            try
                            {
                                await InvalidateRejectedReferenceAsync(
                                    exception, attachments, missingReferenceIndex, cancellationToken);
                            }
                            catch (Exception)
                            {
                                // Cache cleanup must not replace a failure from an exposed stream.
                            }
                        }

                        throw;
                    }
                }
            }
            finally
            {
                if (failed)
                {
                    await DisposeFailedStreamAsync(enumerator);
                }
                else
                {
                    await enumerator.DisposeAsync();
                }
            }

            yield break;
        }
    }

    private void ReportUploads<T>(ImmutableArray<PreparedFileReference<T>> attachments) where T : class
    {
        if (reportUploads is null)
        {
            return;
        }

        var total = attachments.Count(static attachment => attachment.IsRemote);
        if (total > 0)
        {
            reportUploads(attachments.Count(static attachment => attachment.Reused), total);
        }
    }

    public async Task<bool> InvalidateAsync<T>(
        PreparedFileReference<T> prepared,
        CancellationToken cancellationToken = default) where T : class
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.CacheKey is not { } key || prepared.EntryToken is not { } token)
        {
            return false;
        }

        var store = await openStore(cancellationToken);
        return await store.InvalidateAsync(key, token, cancellationToken);
    }

    private async Task<bool> InvalidateRejectedReferenceAsync<T>(
        Exception exception,
        ImmutableArray<PreparedFileReference<T>> attachments,
        Func<Exception, int?> missingReferenceIndex,
        CancellationToken cancellationToken) where T : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (missingReferenceIndex(exception) is not { } index || (uint)index >= (uint)attachments.Length
            || !attachments[index].IsRemote)
        {
            return false;
        }

        try
        {
            await InvalidateAsync(attachments[index], cancellationToken);
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FileAttachmentPreparationException(index, failure);
        }

        return true;
    }

    private static async ValueTask<(bool HasEvent, TEvent Event)> ReadNextAsync<TEvent>(
        IAsyncEnumerator<TEvent> enumerator,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var hasEvent = await enumerator.MoveNextAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return (hasEvent, hasEvent ? enumerator.Current : default!);
    }

    private static async ValueTask DisposeFailedStreamAsync<T>(IAsyncEnumerator<T> enumerator)
    {
        try
        {
            await enumerator.DisposeAsync();
        }
        catch (Exception)
        {
            // A cleanup failure must not replace the original send failure.
        }
    }

    /// <summary>
    /// Prepares every slot in order. A later upload can take long enough for an earlier reference to
    /// lapse, so each remote reference is checked again just before the send and replaced once.
    /// </summary>
    private async Task<ImmutableArray<PreparedFileReference<T>>> PrepareAllAsync<T>(
        IReadOnlyList<Func<CancellationToken, Task<PreparedFileReference<T>>>> prepare,
        CancellationToken cancellationToken) where T : class
    {
        var attachments = new PreparedFileReference<T>[prepare.Count];
        for (var index = 0; index < prepare.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attachments[index] = await prepare[index](cancellationToken);
        }

        var replaced = new bool[attachments.Length];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = Array.FindIndex(attachments, HasExpired);
            if (index < 0)
            {
                return [.. attachments];
            }

            try
            {
                await InvalidateAsync(attachments[index], cancellationToken);
                if (replaced[index])
                {
                    throw new IOException("The remote file reference expired before the request was sent.");
                }
            }
            catch (Exception exception)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new FileAttachmentPreparationException(index, exception);
            }

            attachments[index] = await prepare[index](cancellationToken);
            replaced[index] = true;
        }
    }

    private bool HasExpired<T>(PreparedFileReference<T> attachment) where T : class =>
        attachment.RemoteExpiresUtc is { } expiration && expiration <= _clock.GetUtcNow();

    private static Task<TResult> SendPreparedAsync<TFile, TResult>(
        ImmutableArray<PreparedFileReference<TFile>> attachments,
        Func<ImmutableArray<TFile>, CancellationToken, Task<TResult>> send,
        CancellationToken cancellationToken) where TFile : class
    {
        cancellationToken.ThrowIfCancellationRequested();
        return send(References(attachments), cancellationToken);
    }

    private static ImmutableArray<T> References<T>(ImmutableArray<PreparedFileReference<T>> attachments) where T : class =>
        attachments.Select(attachment => attachment.Reference).ToImmutableArray();

    private async Task<PreparedFileReference<T>> UploadAsync<T>(
        RemoteFileReferenceStore store,
        IAttachmentContent content,
        RemoteFileUploadLease lease,
        Func<Stream, CancellationToken, Task<FileUploadResult<T>>> upload,
        CancellationToken cancellationToken) where T : class
    {
        var published = false;
        var failed = false;
        try
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var renewals = RenewLeaseAsync(store, lease, lifetime);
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
                return new PreparedFileReference<T>(uploaded.Reference, IsRemote: true, RemoteExpiresUtc: uploaded.RemoteExpiresUtc);
            }

            var stored = await store.TryPublishAsync(
                lease, content.Length, uploaded.CacheHandle, uploaded.RemoteExpiresUtc, reuseUntil, cancellationToken);
            published = stored is not null;
            if (published)
            {
                uploaded.OnPublished?.Invoke();
            }

            return new PreparedFileReference<T>(
                uploaded.Reference, published ? lease.Key : null, stored?.EntryToken, IsRemote: true,
                RemoteExpiresUtc: uploaded.RemoteExpiresUtc);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            if (!published)
            {
                // Release after cancellation too. An unreleased lease still expires.
                try
                {
                    await store.ReleaseAsync(lease, CancellationToken.None);
                }
                catch (Exception) when (failed)
                {
                    // Preserve the original upload or cancellation failure.
                }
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

    private async Task RenewLeaseAsync(
        RemoteFileReferenceStore store, RemoteFileUploadLease lease, CancellationTokenSource lifetime)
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
