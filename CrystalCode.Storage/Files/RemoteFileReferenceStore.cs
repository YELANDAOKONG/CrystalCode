using System.Collections.Immutable;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using CrystalCode.Storage.Files.Entities;
using CrystalCode.Storage.Infrastructure;

namespace CrystalCode.Storage.Files;

/// <summary>Stores reusable remote file references and coordinates upload ownership across processes.</summary>
internal sealed class RemoteFileReferenceStore
{
    private const string FileName = "references.db";

    private readonly DbContextOptions<RemoteFileDbContext> _options;
    private readonly TimeProvider _clock;

    private RemoteFileReferenceStore(DbContextOptions<RemoteFileDbContext> options, TimeProvider clock)
    {
        _options = options;
        _clock = clock;
    }

    public static async Task<RemoteFileReferenceStore> OpenAsync(
        string homeDirectory,
        TimeProvider? clock = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(homeDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(Path.Combine(homeDirectory, FileName));
        SqliteDatabaseFile.EnsureExists(path);
        var connectionString = new SqliteConnectionStringBuilder(SqliteDatabaseFile.ConnectionString(path))
        {
            Mode = SqliteOpenMode.ReadWrite
        }.ToString();
        var options = new DbContextOptionsBuilder<RemoteFileDbContext>()
            .UseSqlite(connectionString)
            .AddInterceptors(SqlitePragmaInterceptor.Instance)
            .Options;
        await using var db = new RemoteFileDbContext(options);
        await RemoteFileSchema.EnsureAsync(db, cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;", cancellationToken).ConfigureAwait(false);
        var store = new RemoteFileReferenceStore(options, clock ?? TimeProvider.System);
        // Lookups ignore expired rows but never delete them, so clear them on each open.
        await store.PruneExpiredAsync(cancellationToken).ConfigureAwait(false);
        return store;
    }

    public async Task<RemoteFileReference?> FindAsync(
        RemoteFileKey key,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        await using var db = new RemoteFileDbContext(_options);
        var lookupKey = key.LookupKey.ToArray();
        var now = _clock.GetUtcNow().UtcTicks;
        var row = await db.RemoteFileReferences.AsNoTracking()
            .SingleOrDefaultAsync(item => item.LookupKey == lookupKey && item.ReuseUntilUtc > now, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : new RemoteFileReference(
            ContentBytes: row.ContentBytes,
            Handle: row.Handle.ToImmutableArray(),
            EntryToken: row.EntryToken,
            RecordedUtc: new DateTimeOffset(row.RecordedUtc, TimeSpan.Zero),
            RemoteExpiresUtc: row.RemoteExpiresUtc is { } expires ? new DateTimeOffset(expires, TimeSpan.Zero) : null,
            ReuseUntilUtc: new DateTimeOffset(row.ReuseUntilUtc, TimeSpan.Zero));
    }

    /// <summary>Returns null when a reusable reference or an active lease already exists.</summary>
    public async Task<RemoteFileUploadLease?> TryAcquireAsync(
        RemoteFileKey key,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        await using var db = new RemoteFileDbContext(_options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        var lookupKey = key.LookupKey.ToArray();
        var hasReference = await db.RemoteFileReferences
            .AnyAsync(row => row.LookupKey == lookupKey && row.ReuseUntilUtc > now.UtcTicks, cancellationToken)
            .ConfigureAwait(false);
        if (hasReference)
        {
            return null;
        }

        var row = await db.RemoteFileUploadLeases.FindAsync([lookupKey], cancellationToken).ConfigureAwait(false);
        if (row is { } active && active.LeaseUntilUtc > now.UtcTicks)
        {
            return null;
        }

        if (row is null)
        {
            row = new RemoteFileUploadLeaseEntity { LookupKey = lookupKey };
            db.RemoteFileUploadLeases.Add(row);
        }

        row.Token = Guid.NewGuid();
        row.LeaseUntilUtc = (now + duration).UtcTicks;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new RemoteFileUploadLease(key, row.Token);
    }

    public async Task<bool> TryRenewAsync(
        RemoteFileUploadLease lease,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        await using var db = new RemoteFileDbContext(_options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        var untilTicks = (now + duration).UtcTicks;
        var active = ActiveLease(db, lease, now);
        var renewed = await active.ExecuteUpdateAsync(
            setters => setters.SetProperty(row => row.LeaseUntilUtc, row => Math.Max(row.LeaseUntilUtc, untilTicks)),
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return renewed == 1;
    }

    /// <summary>Publishes a ready reference and releases its active lease in one transaction.</summary>
    public async Task<RemoteFileReference?> TryPublishAsync(
        RemoteFileUploadLease lease,
        long contentBytes,
        ImmutableArray<byte> handle,
        DateTimeOffset? remoteExpiresUtc,
        DateTimeOffset reuseUntilUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(contentBytes);
        if (handle.IsDefaultOrEmpty || handle.Length > RemoteFileDbContext.MaximumHandleBytes)
        {
            throw new ArgumentException("The remote file handle is empty or exceeds the storage limit.", nameof(handle));
        }

        if (remoteExpiresUtc is { } expiration && reuseUntilUtc > expiration)
        {
            throw new ArgumentOutOfRangeException(nameof(reuseUntilUtc), "Reuse cannot outlast remote expiration.");
        }

        await using var db = new RemoteFileDbContext(_options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        if (reuseUntilUtc <= now
            || await ActiveLease(db, lease, now).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) == 0)
        {
            return null;
        }

        var key = lease.Key;
        var lookupKey = key.LookupKey.ToArray();
        var next = new RemoteFileReferenceEntity
        {
            LookupKey = lookupKey,
            ContentHashAlgorithm = key.ContentHashAlgorithm,
            ContentHash = key.ContentHash.ToArray(),
            ContentBytes = contentBytes,
            Adapter = key.Adapter,
            Endpoint = key.Endpoint,
            Scope = key.Scope,
            UploadProfile = key.UploadProfile.ToArray(),
            Handle = handle.ToArray(),
            EntryToken = Guid.NewGuid(),
            RecordedUtc = now.UtcTicks,
            RemoteExpiresUtc = remoteExpiresUtc?.UtcTicks,
            ReuseUntilUtc = reuseUntilUtc.UtcTicks
        };
        var existing = await db.RemoteFileReferences.FindAsync([lookupKey], cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            db.RemoteFileReferences.Add(next);
        }
        else
        {
            db.Entry(existing).CurrentValues.SetValues(next);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new RemoteFileReference(
            contentBytes, handle, next.EntryToken, now, remoteExpiresUtc?.ToUniversalTime(), reuseUntilUtc.ToUniversalTime());
    }

    public async Task<bool> ReleaseAsync(
        RemoteFileUploadLease lease,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lease);
        await using var db = new RemoteFileDbContext(_options);
        return await OwnedLease(db, lease).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<bool> InvalidateAsync(
        RemoteFileKey key,
        Guid entryToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        await using var db = new RemoteFileDbContext(_options);
        var lookupKey = key.LookupKey.ToArray();
        return await db.RemoteFileReferences
            .Where(row => row.LookupKey == lookupKey && row.EntryToken == entryToken)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task PruneExpiredAsync(CancellationToken cancellationToken = default)
    {
        await using var db = new RemoteFileDbContext(_options);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow().UtcTicks;
        await db.RemoteFileReferences.Where(row => row.ReuseUntilUtc <= now)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.RemoteFileUploadLeases.Where(row => row.LeaseUntilUtc <= now)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static IQueryable<RemoteFileUploadLeaseEntity> OwnedLease(
        RemoteFileDbContext db,
        RemoteFileUploadLease lease)
    {
        var lookupKey = lease.Key.LookupKey.ToArray();
        return db.RemoteFileUploadLeases.Where(row => row.LookupKey == lookupKey && row.Token == lease.Token);
    }

    private static IQueryable<RemoteFileUploadLeaseEntity> ActiveLease(
        RemoteFileDbContext db,
        RemoteFileUploadLease lease,
        DateTimeOffset now) =>
        OwnedLease(db, lease).Where(row => row.LeaseUntilUtc > now.UtcTicks);
}
