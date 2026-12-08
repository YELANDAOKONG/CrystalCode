using System.Collections.Immutable;
using System.Security.Cryptography;

using Microsoft.Data.Sqlite;

using Xunit;

using CrystalCode.Storage.Files;
using CrystalCode.Storage.Infrastructure;

namespace CrystalCode.Engine.Tests.Home;

public sealed class RemoteFileReferenceStoreTests
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(1);
    private static readonly ImmutableArray<byte> Handle = [0, 255, 17];

    [Fact]
    public async Task Publish_RoundTripsOpaqueHandleAndIsolatesKeyFields()
    {
        using var home = new TemporaryHome();
        var clock = new TestClock();
        var store = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);
        var key = CreateKey();
        var lease = Assert.IsType<RemoteFileUploadLease>(await store.TryAcquireAsync(key, LeaseDuration));
        var reuseUntil = clock.GetUtcNow().AddHours(1);
        var remoteExpires = reuseUntil.AddMinutes(1);

        Assert.NotNull(await store.TryPublishAsync(lease, 42, Handle, remoteExpires, reuseUntil));
        var reopened = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);
        var reference = Assert.IsType<RemoteFileReference>(await reopened.FindAsync(CreateKey()));
        Assert.Equal(42, reference.ContentBytes);
        Assert.Equal(Handle.ToArray(), reference.Handle.ToArray());
        Assert.Equal(clock.GetUtcNow(), reference.RecordedUtc);
        Assert.Equal(remoteExpires, reference.RemoteExpiresUtc);
        Assert.Equal(reuseUntil, reference.ReuseUntilUtc);
        Assert.Null(await reopened.TryAcquireAsync(key, LeaseDuration));
        Assert.False(await reopened.ReleaseAsync(lease));
        Assert.Null(await reopened.FindAsync(CreateKey(scope: "other-scope")));
        Assert.Null(await reopened.FindAsync(CreateKey(endpoint: "other-endpoint")));
        Assert.Null(await reopened.FindAsync(CreateKey(adapter: "other-adapter")));
        Assert.Null(await reopened.FindAsync(CreateKey(profile: "other-profile")));
        Assert.Null(await reopened.FindAsync(CreateKey(content: "other-content")));
        var sameDigestOtherAlgorithm = new RemoteFileKey(
            RemoteFileHashAlgorithm.Sha3_256, key.ContentHash, key.Adapter, key.Endpoint, key.Scope, key.UploadProfile);
        Assert.Null(await reopened.FindAsync(sameDigestOtherAlgorithm));
        await using var connection = OpenDatabase(home);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT ContentHashAlgorithm, ContentHash FROM RemoteFileReferences;";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal((int)RemoteFileHashAlgorithm.Sha256, reader.GetInt32(0));
        Assert.Equal(key.ContentHash.ToArray(), (byte[])reader.GetValue(1));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(home.Root, "references.db")));
        }
    }

    [Fact]
    public void LookupKey_DistinguishesBoundariesOfVariableLengthFields()
    {
        var first = CreateKey(adapter: "ab", endpoint: "c");
        var second = CreateKey(adapter: "a", endpoint: "bc");

        Assert.NotEqual(first.LookupKey.ToArray(), second.LookupKey.ToArray());
    }

    [Fact]
    public void LookupKey_RejectsAnUnknownAlgorithmAndAnInvalidDigestLength()
    {
        var digest = Digest("content");
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new RemoteFileKey((RemoteFileHashAlgorithm)0, digest, "adapter", "endpoint", "scope", digest));
        Assert.Throws<ArgumentException>(() =>
            new RemoteFileKey(RemoteFileHashAlgorithm.Sha256, [1], "adapter", "endpoint", "scope", digest));
    }

    [Theory]
    [InlineData((int)RemoteFileHashAlgorithm.Sha224, 28, 29)]
    [InlineData((int)RemoteFileHashAlgorithm.Sha256, 32, 33)]
    [InlineData((int)RemoteFileHashAlgorithm.Sha384, 48, 49)]
    [InlineData((int)RemoteFileHashAlgorithm.Sha512, 64, 65)]
    [InlineData((int)RemoteFileHashAlgorithm.Sha512_224, 28, 29)]
    [InlineData((int)RemoteFileHashAlgorithm.Sha512_256, 32, 33)]
    [InlineData((int)RemoteFileHashAlgorithm.Sha3_224, 28, 29)]
    [InlineData((int)RemoteFileHashAlgorithm.Sha3_256, 32, 33)]
    [InlineData((int)RemoteFileHashAlgorithm.Sha3_384, 48, 49)]
    [InlineData((int)RemoteFileHashAlgorithm.Sha3_512, 64, 65)]
    [InlineData((int)RemoteFileHashAlgorithm.Shake128, 40, 31)]
    [InlineData((int)RemoteFileHashAlgorithm.Shake256, 80, 63)]
    public async Task DigestLength_IsValidatedByTheKeyAndDatabase(int algorithmId, int validLength, int invalidLength)
    {
        using var home = new TemporaryHome();
        var clock = new TestClock();
        var store = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);
        var algorithm = (RemoteFileHashAlgorithm)algorithmId;

        RemoteFileKey CreateWithLength(int length) =>
            new(algorithm, ImmutableArray.Create(new byte[length]), "adapter", "endpoint", "scope", Digest("profile"));

        Assert.Throws<ArgumentException>(() => CreateWithLength(invalidLength));
        var key = CreateWithLength(validLength);
        var lease = Assert.IsType<RemoteFileUploadLease>(await store.TryAcquireAsync(key, LeaseDuration));
        Assert.NotNull(await store.TryPublishAsync(lease, 42, Handle, null, clock.Now.AddHours(1)));
        Assert.NotNull(await store.FindAsync(key));

        await using var connection = OpenDatabase(home);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE RemoteFileReferences SET ContentHash = zeroblob($length);";
        command.Parameters.AddWithValue("$length", invalidLength);
        var failure = await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
        Assert.Contains("CK_Reference_ContentHash", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Acquire_ConcurrentConnectionsHaveOneOwnerAndFenceAnExpiredOwner()
    {
        using var home = new TemporaryHome();
        var clock = new TestClock();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = CreateKey();

        async Task<RemoteFileUploadLease?> ClaimAsync()
        {
            await start.Task;
            var store = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);
            return await store.TryAcquireAsync(key, LeaseDuration);
        }

        var claimants = new Task<RemoteFileUploadLease?>[8];
        for (var index = 0; index < claimants.Length; index++)
        {
            claimants[index] = ClaimAsync();
        }

        start.SetResult();
        var claims = await Task.WhenAll(claimants);
        var oldLease = Assert.Single(claims.OfType<RemoteFileUploadLease>());
        var reopened = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);

        clock.Now += LeaseDuration;
        Assert.Null(await reopened.TryPublishAsync(oldLease, 42, Handle, null, clock.Now.AddHours(1)));
        Assert.False(await reopened.TryRenewAsync(oldLease, LeaseDuration));
        var newLease = Assert.IsType<RemoteFileUploadLease>(await reopened.TryAcquireAsync(key, LeaseDuration));
        Assert.Null(await reopened.TryPublishAsync(oldLease, 42, Handle, null, clock.Now.AddHours(1)));
        Assert.False(await reopened.ReleaseAsync(oldLease));

        clock.Now += TimeSpan.FromSeconds(30);
        Assert.True(await reopened.TryRenewAsync(newLease, LeaseDuration));
        clock.Now += TimeSpan.FromSeconds(30);
        Assert.Null(await reopened.TryAcquireAsync(key, LeaseDuration));
        Assert.NotNull(await reopened.TryPublishAsync(newLease, 42, Handle, null, clock.Now.AddHours(1)));
    }

    [Fact]
    public async Task Invalidate_AnOldObservationCannotRemoveANewerReference()
    {
        using var home = new TemporaryHome();
        var clock = new TestClock();
        var store = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);
        var key = CreateKey();
        var firstLease = Assert.IsType<RemoteFileUploadLease>(await store.TryAcquireAsync(key, LeaseDuration));
        Assert.NotNull(await store.TryPublishAsync(firstLease, 42, Handle, null, clock.Now.AddMinutes(1)));
        var oldEntry = Assert.IsType<RemoteFileReference>(await store.FindAsync(key));
        Assert.Null(oldEntry.RemoteExpiresUtc);

        clock.Now = oldEntry.ReuseUntilUtc;
        Assert.Null(await store.FindAsync(key));
        var secondLease = Assert.IsType<RemoteFileUploadLease>(await store.TryAcquireAsync(key, LeaseDuration));
        Assert.NotNull(await store.TryPublishAsync(secondLease, 42, Handle, null, clock.Now.AddHours(1)));
        var newEntry = Assert.IsType<RemoteFileReference>(await store.FindAsync(key));

        Assert.False(await store.InvalidateAsync(key, oldEntry.EntryToken));
        Assert.Equal(newEntry.EntryToken, (await store.FindAsync(key))?.EntryToken);
        Assert.True(await store.InvalidateAsync(key, newEntry.EntryToken));
        Assert.Null(await store.FindAsync(key));
    }

    [Fact]
    public async Task PruneExpired_RemovesOnlyExpiredEntriesAndLeases()
    {
        using var home = new TemporaryHome();
        var clock = new TestClock();
        var store = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);
        var expiredKey = CreateKey(content: "expired entry");
        var expiredLeaseKey = CreateKey(content: "expired lease");
        var activeKey = CreateKey(content: "active entry");
        var activeLeaseKey = CreateKey(content: "active lease");
        var shortEntry = Assert.IsType<RemoteFileUploadLease>(await store.TryAcquireAsync(expiredKey, LeaseDuration));
        var longEntry = Assert.IsType<RemoteFileUploadLease>(await store.TryAcquireAsync(activeKey, LeaseDuration));
        Assert.NotNull(await store.TryAcquireAsync(expiredLeaseKey, LeaseDuration));
        Assert.NotNull(await store.TryAcquireAsync(activeLeaseKey, TimeSpan.FromHours(1)));
        Assert.NotNull(await store.TryPublishAsync(shortEntry, 42, Handle, null, clock.Now + LeaseDuration));
        Assert.NotNull(await store.TryPublishAsync(longEntry, 42, Handle, null, clock.Now.AddHours(1)));

        clock.Now += LeaseDuration;
        await store.PruneExpiredAsync();
        await using var connection = OpenDatabase(home);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT count(*) FROM RemoteFileReferences) + (SELECT count(*) FROM RemoteFileUploadLeases);";
        Assert.Equal(2L, await command.ExecuteScalarAsync());
        Assert.NotNull(await store.FindAsync(activeKey));
        Assert.Null(await store.TryAcquireAsync(activeLeaseKey, LeaseDuration));
    }

    [Fact]
    public async Task Open_RemovesExpiredEntriesAndLeasesLeftByEarlierProcesses()
    {
        using var home = new TemporaryHome();
        var clock = new TestClock();
        var store = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);
        var entry = Assert.IsType<RemoteFileUploadLease>(await store.TryAcquireAsync(CreateKey(content: "entry"), LeaseDuration));
        Assert.NotNull(await store.TryPublishAsync(entry, 42, Handle, null, clock.Now + LeaseDuration));
        Assert.NotNull(await store.TryAcquireAsync(CreateKey(content: "lease"), LeaseDuration));

        clock.Now += LeaseDuration;
        await RemoteFileReferenceStore.OpenAsync(home.Root, clock);

        await using var connection = OpenDatabase(home);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT (SELECT count(*) FROM RemoteFileReferences) + (SELECT count(*) FROM RemoteFileUploadLeases);";
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task Open_RebuildsMismatchedCacheSchemaWithoutAVersionAndPreservesForeignTables()
    {
        using var home = new TemporaryHome();
        var path = Path.Combine(home.Root, "references.db");
        SqliteDatabaseFile.EnsureExists(path);
        await using var connection = OpenDatabase(home);
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE RemoteFileReferences (OldValue TEXT);
            INSERT INTO RemoteFileReferences VALUES ('stale reference');
            """;
        await command.ExecuteNonQueryAsync();

        var store = await RemoteFileReferenceStore.OpenAsync(home.Root);
        Assert.Null(await store.FindAsync(CreateKey()));
        Assert.NotNull(await store.TryAcquireAsync(CreateKey(), LeaseDuration));
        command.CommandText = "PRAGMA user_version;";
        Assert.Equal(0L, await command.ExecuteScalarAsync());

        command.CommandText = "CREATE TABLE Unrelated (Value TEXT); INSERT INTO Unrelated VALUES ('keep');";
        await command.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<InvalidDataException>(() => RemoteFileReferenceStore.OpenAsync(home.Root));
        command.CommandText = "SELECT Value FROM Unrelated;";
        Assert.Equal("keep", await command.ExecuteScalarAsync());
    }

    private static RemoteFileKey CreateKey(
        string adapter = "test-adapter",
        string endpoint = "test-endpoint",
        string scope = "test-scope",
        string profile = "test-profile",
        string content = "test-content") =>
        new(RemoteFileHashAlgorithm.Sha256, Digest(content), adapter, endpoint, scope, Digest(profile));

    private static ImmutableArray<byte> Digest(string value) =>
        SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)).ToImmutableArray();

    private static SqliteConnection OpenDatabase(TemporaryHome home)
    {
        var connection = new SqliteConnection(SqliteDatabaseFile.ConnectionString(Path.Combine(home.Root, "references.db")));
        connection.Open();
        return connection;
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
