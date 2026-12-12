using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

using Xunit;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Tests.Home;
using CrystalCode.Storage.Files;

namespace CrystalCode.Engine.Tests.Files;

public sealed class FileReferencePreparationTests
{
    private static readonly byte[] Png =
        [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3, 4];

    private static readonly ImmutableArray<byte> Profile = SHA256.HashData("profile"u8).ToImmutableArray();
    private static readonly FileReferenceScope Scope = new("test-files", "test-endpoint", "test-scope", Profile);

    [Fact]
    public void SweepStale_RemovesOnlyOldSnapshotFilesLeftByAnEarlierProcess()
    {
        var directory = Directory.CreateTempSubdirectory("crystal-sweep-");
        try
        {
            SweepAndAssert(directory.FullName);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static void SweepAndAssert(string root)
    {
        var now = DateTime.UtcNow;
        string Create(string name, TimeSpan age)
        {
            var path = Path.Combine(root, name);
            File.WriteAllText(path, "x");
            File.SetLastWriteTimeUtc(path, now - age);
            return path;
        }

        var stale = Create("crystal-attachment-old.tmp", TimeSpan.FromDays(2));
        var fresh = Create("crystal-attachment-new.tmp", TimeSpan.FromMinutes(5));
        var unrelated = Create("other-old.tmp", TimeSpan.FromDays(2));

        AttachmentSnapshot.SweepStale(root, TimeSpan.FromHours(24), now);

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(unrelated));
        AttachmentSnapshot.SweepStale(Path.Combine(root, "missing"), TimeSpan.FromHours(24), now);
    }

    [Fact]
    public async Task Snapshot_UsesFixedBytesAndEnforcesTheByteLimit()
    {
        var bytes = new byte[] { 1, 2, 3 };
        using var input = new MemoryStream(bytes);
        using var snapshot = await AttachmentSnapshot.CreateAsync(input, 3);
        bytes[0] = 9;
        await using var first = snapshot.OpenRead();
        await using var second = snapshot.OpenRead();
        Assert.Equal(1, first.ReadByte());
        Assert.Equal(1, second.ReadByte());
        Assert.Equal(SHA256.HashData(new byte[] { 1, 2, 3 }), snapshot.ContentHash.ToArray());
        input.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => AttachmentSnapshot.CreateAsync(input, 2));
        input.Position = input.Length;
        await Assert.ThrowsAsync<InvalidDataException>(() => AttachmentSnapshot.CreateAsync(input, 3));
    }

    [Fact]
    public async Task Prepare_SavedImageKeepsVerifiedBytesAndSharesAReferenceWithATemporarySnapshot()
    {
        using var home = new TemporaryHome();
        var media = new AttachmentBlobStore(home.Home);
        var hash = media.Store(ResourceKind.Image, Png, "image/png");
        var content = Assert.IsType<StoredAttachmentContent>(media.ReadAttachment(ResourceKind.Image, hash, "image/png", Png.Length));
        var mediaPath = Path.Combine(home.Home.MediaDirectory, hash);

        await using var reader = content.OpenRead();
        Assert.False(reader.CanWrite);
        Assert.Equal(Png[0], reader.ReadByte());
        Assert.Equal(Png.Length, content.Length);
        Assert.Equal(Convert.FromHexString(hash), content.ContentHash.ToArray());

        using var input = new MemoryStream(Png);
        using var snapshot = await AttachmentSnapshot.CreateAsync(input, Png.Length);
        await File.WriteAllBytesAsync(mediaPath, Png[..^1]);
        var clock = new TestClock();
        var store = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);
        var prepare = new FileReferencePreparation(store, clock);
        var uploads = 0;

        async Task<FileUploadResult<string>> UploadAsync(Stream file, CancellationToken token)
        {
            uploads++;
            using var bytes = new MemoryStream();
            await file.CopyToAsync(bytes, token);
            Assert.Equal(Png, bytes.ToArray());
            return Ready("file-1", "file-1", clock.Now.AddHours(1));
        }

        var first = await prepare.PrepareAsync(content, Scope, DecodeId, UploadAsync);
        var second = await prepare.PrepareAsync(snapshot, Scope, DecodeId, UploadAsync);
        Assert.NotNull(first.EntryToken);
        Assert.Equal(first.EntryToken, second.EntryToken);
        Assert.Equal(1, uploads);
        Assert.Equal(Png[..^1], await File.ReadAllBytesAsync(mediaPath));
    }

    [Fact]
    public void SavedImage_RejectsUnavailableDamagedOrMismatchedMedia()
    {
        using var home = new TemporaryHome();
        var media = new AttachmentBlobStore(home.Home);
        var hash = media.Store(ResourceKind.Image, Png, "image/png");
        var mediaPath = Path.Combine(home.Home.MediaDirectory, hash);

        Assert.Null(media.ReadAttachment(ResourceKind.Image, hash, "image/jpeg", Png.Length));
        Assert.Null(media.ReadAttachment(ResourceKind.Image, hash, "image/png", Png.Length - 1));
        Assert.Null(media.ReadAttachment(ResourceKind.Image, "../not-a-hash", "image/png", Png.Length));

        var modified = Png.ToArray();
        modified[^1] ^= 1;
        File.WriteAllBytes(mediaPath, modified);
        Assert.Null(media.ReadAttachment(ResourceKind.Image, hash, "image/png", Png.Length));

        File.Delete(mediaPath);
        Assert.Null(media.ReadAttachment(ResourceKind.Image, hash, "image/png", Png.Length));
    }

    [Fact]
    public async Task Prepare_ConcurrentRequestsShareAnUploadAndUseThePersistedHandle()
    {
        using var home = new TemporaryHome();
        using var snapshot = await CreateSnapshotAsync();
        var clock = new TestClock();
        var owner = new FileReferencePreparation(await RemoteFileReferenceStore.OpenAsync(home.Root, clock), clock);
        var follower = new FileReferencePreparation(await RemoteFileReferenceStore.OpenAsync(home.Root, clock), clock);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uploads = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        async Task<FileUploadResult<Uri>> UploadAsync(Stream file, CancellationToken token)
        {
            Interlocked.Increment(ref uploads);
            started.TrySetResult();
            await finish.Task.WaitAsync(token);
            using var reader = new StreamReader(file, leaveOpen: true);
            Assert.Equal("file bytes", await reader.ReadToEndAsync(token));
            return Ready(new Uri("https://files.example/id"), "id", clock.Now.AddHours(1));
        }

        var first = owner.PrepareAsync(snapshot, Scope, DecodeUri, UploadAsync, timeout.Token);
        await started.Task.WaitAsync(timeout.Token);
        var second = follower.PrepareAsync(snapshot, Scope, DecodeUri, UploadAsync, timeout.Token);
        finish.SetResult();
        var prepared = await Task.WhenAll(first, second);
        Assert.All(prepared, item => Assert.Equal(new Uri("https://files.example/id"), item.Reference));
        Assert.Equal(1, uploads);
        Assert.NotNull(prepared[0].EntryToken);
        Assert.Equal(prepared[0].EntryToken, prepared[1].EntryToken);
    }

    [Fact]
    public async Task Prepare_ReuploadsExpiredOrUnreadableHandlesAndFencesAnOldInvalidation()
    {
        using var home = new TemporaryHome();
        using var snapshot = await CreateSnapshotAsync();
        var clock = new TestClock();
        var prepare = new FileReferencePreparation(await RemoteFileReferenceStore.OpenAsync(home.Root, clock), clock);
        var uploads = 0;

        Task<FileUploadResult<string>> UploadAsync(Stream file, CancellationToken token)
        {
            var id = $"file-{++uploads}";
            return Task.FromResult(Ready(id, id, clock.Now.AddMinutes(1)));
        }

        var first = await prepare.PrepareAsync(snapshot, Scope, DecodeId, UploadAsync);
        clock.Now += TimeSpan.FromMinutes(1);
        var second = await prepare.PrepareAsync(snapshot, Scope, DecodeId, UploadAsync);
        Assert.Equal("file-2", second.Reference);
        Assert.False(await prepare.InvalidateAsync(first));
        var third = await prepare.PrepareAsync(
            snapshot, Scope, (_, _) => ValueTask.FromResult<string?>(null), UploadAsync);
        Assert.Equal("file-3", third.Reference);
        Assert.False(await prepare.InvalidateAsync(second));
    }

    [Fact]
    public async Task Prepare_AnUnscopedOrNonpersistableReferenceNeverEntersTheIndex()
    {
        using var home = new TemporaryHome();
        using var snapshot = await CreateSnapshotAsync();
        var store = await RemoteFileReferenceStore.OpenAsync(home.Root);
        var prepare = new FileReferencePreparation(store);
        var calls = 0;

        Task<FileUploadResult<string>> UploadAsync(Stream file, CancellationToken token)
        {
            calls++;
            return Task.FromResult(calls == 1
                ? Ready("unscoped", "unscoped", DateTimeOffset.UtcNow.AddHours(1))
                : new FileUploadResult<string>("temporary"));
        }

        var first = await prepare.PrepareAsync(snapshot, null, DecodeId, UploadAsync);
        var second = await prepare.PrepareAsync(snapshot, Scope, DecodeId, UploadAsync);
        var third = await prepare.PrepareAsync(snapshot, Scope, DecodeId, UploadAsync);
        Assert.Equal(3, calls);
        Assert.All(new[] { first, second, third }, item => Assert.Null(item.EntryToken));
        Assert.NotNull(await store.TryAcquireAsync(CreateKey(snapshot), TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task Prepare_CancelledUploadReleasesTheLeaseForAnotherRequest()
    {
        using var home = new TemporaryHome();
        using var snapshot = await CreateSnapshotAsync();
        var store = await RemoteFileReferenceStore.OpenAsync(home.Root);
        var prepare = new FileReferencePreparation(store);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        Task<FileUploadResult<string>> UploadAsync(Stream file, CancellationToken token)
        {
            cancellation.Cancel();
            return Task.FromCanceled<FileUploadResult<string>>(token);
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            prepare.PrepareAsync(snapshot, Scope, DecodeId, UploadAsync, cancellation.Token));
        Assert.NotNull(await store.TryAcquireAsync(CreateKey(snapshot), TimeSpan.FromMinutes(1)));
    }

    [Fact]
    public async Task Send_PreparesAllAttachmentsAndRetriesAKnownMissingReferenceOnlyOnce()
    {
        using var home = new TemporaryHome();
        using var snapshot = await CreateSnapshotAsync();
        var clock = new TestClock();
        var store = await RemoteFileReferenceStore.OpenAsync(home.Root, clock);
        var prepare = new FileReferencePreparation(store, clock);
        var uploads = 0;
        var sends = 0;

        Task<FileUploadResult<string>> UploadAsync(Stream file, CancellationToken token)
        {
            var id = $"file-{++uploads}";
            return Task.FromResult(Ready(id, id, clock.Now.AddHours(1)));
        }

        Task<string> SendAsync(ImmutableArray<string> files, CancellationToken token)
        {
            sends++;
            Assert.Equal(new[] { "inline", $"file-{sends}" }, files.ToArray());
            return Task.FromException<string>(new MissingReferenceException());
        }

        await Assert.ThrowsAsync<MissingReferenceException>(() => prepare.SendAsync<string, string>(
            [
                _ => Task.FromResult(new PreparedFileReference<string>("inline")),
                token => prepare.PrepareAsync(snapshot, Scope, DecodeId, UploadAsync, token)
            ],
            SendAsync,
            exception => exception is MissingReferenceException ? 1 : null));
        Assert.Equal(2, sends);
        Assert.Equal(2, uploads);
        Assert.Null(await store.FindAsync(CreateKey(snapshot)));
    }

    [Fact]
    public async Task Send_ReplacesAnEarlierReferenceThatExpiredWhileALaterOneUploaded()
    {
        using var home = new TemporaryHome();
        using var first = await CreateSnapshotAsync();
        using var secondSource = new MemoryStream("other bytes"u8.ToArray());
        using var second = await AttachmentSnapshot.CreateAsync(secondSource, 1024);
        var clock = new TestClock();
        var prepare = new FileReferencePreparation(await RemoteFileReferenceStore.OpenAsync(home.Root, clock), clock);
        var firstUploads = 0;
        string? sent = null;

        Task<FileUploadResult<string>> UploadFirstAsync(Stream file, CancellationToken token)
        {
            var id = $"first-{++firstUploads}";
            return Task.FromResult(new FileUploadResult<string>(
                id, Encoding.UTF8.GetBytes(id).ToImmutableArray(), clock.Now.AddMinutes(5), clock.Now.AddMinutes(10)));
        }

        Task<FileUploadResult<string>> UploadSecondAsync(Stream file, CancellationToken token)
        {
            // The slow upload outlasts the first reference. Later calls to the first slot get a fresh one.
            if (firstUploads == 1)
            {
                clock.Now += TimeSpan.FromMinutes(11);
            }

            return Task.FromResult(Ready("second", "second", clock.Now.AddHours(1)));
        }

        await prepare.SendAsync<string, string>(
            [
                token => prepare.PrepareAsync(first, Scope, DecodeId, UploadFirstAsync, token),
                token => prepare.PrepareAsync(second, Scope, DecodeId, UploadSecondAsync, token)
            ],
            (files, _) =>
            {
                sent = files[0];
                return Task.FromResult("done");
            },
            _ => null);

        Assert.Equal("first-2", sent);
        Assert.Equal(2, firstUploads);
    }

    [Fact]
    public async Task Send_RechecksEarlierSlotsAfterReplacingALaterSlot()
    {
        using var home = new TemporaryHome();
        var clock = new TestClock();
        var prepare = new FileReferencePreparation(await RemoteFileReferenceStore.OpenAsync(home.Root, clock), clock);
        var earlierCalls = 0;
        var laterCalls = 0;

        var result = await prepare.SendAsync<string, string>(
        [
            _ => Task.FromResult(new PreparedFileReference<string>(
                $"earlier-{++earlierCalls}", IsRemote: true, RemoteExpiresUtc: clock.Now.AddMinutes(5))),
            _ =>
            {
                if (++laterCalls == 2)
                {
                    clock.Now += TimeSpan.FromMinutes(6);
                }

                return Task.FromResult(new PreparedFileReference<string>(
                    $"later-{laterCalls}", IsRemote: true, RemoteExpiresUtc: clock.Now.AddMinutes(laterCalls == 1 ? 0 : 30)));
            }
        ],
        (files, _) =>
        {
            Assert.Equal(new[] { "earlier-2", "later-2" }, files);
            return Task.FromResult("done");
        }, _ => null);

        Assert.Equal("done", result);
    }

    [Fact]
    public async Task Send_FailsPreparationWhenAReplacementIsAlreadyExpired()
    {
        using var home = new TemporaryHome();
        using var snapshot = await CreateSnapshotAsync();
        var clock = new TestClock();
        var prepare = new FileReferencePreparation(await RemoteFileReferenceStore.OpenAsync(home.Root, clock), clock);
        var sends = 0;

        Task<FileUploadResult<string>> UploadAsync(Stream file, CancellationToken token)
        {
            // Each upload reports an expiry that passes before the send.
            var expires = clock.Now.AddSeconds(1);
            return Task.FromResult(new FileUploadResult<string>("file", default, null, expires));
        }

        var failure = await Assert.ThrowsAsync<FileAttachmentPreparationException>(() => prepare.SendAsync<string, string>(
            [
                async token =>
                {
                    var prepared = await prepare.PrepareAsync(snapshot, null, DecodeId, UploadAsync, token);
                    clock.Now += TimeSpan.FromSeconds(2);
                    return prepared;
                }
            ],
            (_, _) =>
            {
                sends++;
                return Task.FromResult("done");
            },
            _ => null));
        Assert.Equal(0, failure.AttachmentIndex);
        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task Send_DoesNotReplayAnUnclassifiedProviderFailure()
    {
        using var home = new TemporaryHome();
        var prepare = new FileReferencePreparation(await RemoteFileReferenceStore.OpenAsync(home.Root));
        var sends = 0;
        var failure = new IOException("Provider failure.");

        var actual = await Assert.ThrowsAsync<IOException>(() => prepare.SendAsync<string, string>(
            [_ => Task.FromResult(new PreparedFileReference<string>("inline"))],
            (_, _) =>
            {
                sends++;
                return Task.FromException<string>(failure);
            },
            _ => null));
        Assert.Same(failure, actual);
        Assert.Equal(1, sends);
    }

    [Fact]
    public async Task Send_DoesNotSendOrReplayIfAttachmentPreparationFails()
    {
        using var home = new TemporaryHome();
        var prepare = new FileReferencePreparation(await RemoteFileReferenceStore.OpenAsync(home.Root));
        var sends = 0;
        var classified = 0;
        var failure = new IOException("Attachment preparation failed.");

        var actual = await Assert.ThrowsAsync<IOException>(() => prepare.SendAsync<string, string>(
            [_ => Task.FromException<PreparedFileReference<string>>(failure)],
            (_, _) =>
            {
                sends++;
                return Task.FromResult("result");
            },
            _ =>
            {
                classified++;
                return 0;
            }));
        Assert.Same(failure, actual);
        Assert.Equal(0, sends);
        Assert.Equal(0, classified);
    }

    private static ValueTask<string?> DecodeId(ImmutableArray<byte> handle, CancellationToken token) =>
        ValueTask.FromResult<string?>(Encoding.UTF8.GetString(handle.AsSpan()));

    private static ValueTask<Uri?> DecodeUri(ImmutableArray<byte> handle, CancellationToken token) =>
        ValueTask.FromResult<Uri?>(new Uri("https://files.example/" + Encoding.UTF8.GetString(handle.AsSpan())));

    private static FileUploadResult<T> Ready<T>(T reference, string handle, DateTimeOffset reuseUntil) where T : class =>
        new(reference, Encoding.UTF8.GetBytes(handle).ToImmutableArray(), reuseUntil);

    private static async Task<AttachmentSnapshot> CreateSnapshotAsync()
    {
        using var source = new MemoryStream("file bytes"u8.ToArray());
        return await AttachmentSnapshot.CreateAsync(source, 1024);
    }

    private static RemoteFileKey CreateKey(AttachmentSnapshot snapshot) =>
        new(RemoteFileHashAlgorithm.Sha256, snapshot.ContentHash, Scope.Adapter, Scope.Endpoint, Scope.AuthorizationScope, Profile);

    private sealed class MissingReferenceException : Exception;

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
