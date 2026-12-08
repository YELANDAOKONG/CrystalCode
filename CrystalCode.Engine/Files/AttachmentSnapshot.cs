using System.Buffers;
using System.Collections.Immutable;
using System.Security.Cryptography;

using CrystalCode.Engine.Files.Interfaces;

namespace CrystalCode.Engine.Files;

/// <summary>Owns the temporary copy of an already-authorized attachment.</summary>
internal sealed class AttachmentSnapshot : IAttachmentContent, IDisposable
{
    private const int BufferBytes = 64 * 1024;
    private const string FilePrefix = "crystal-attachment-";
    private const string FilePattern = FilePrefix + "*.tmp";
    private static readonly TimeSpan StaleAfter = TimeSpan.FromHours(24);

    private static int _swept;

    private readonly string _path;
    private bool _disposed;

    private AttachmentSnapshot(string path, long length, ImmutableArray<byte> contentHash)
    {
        _path = path;
        Length = length;
        ContentHash = contentHash;
    }

    public long Length { get; }
    public ImmutableArray<byte> ContentHash { get; }

    /// <summary>Copies from the current stream position. The caller owns the source stream.</summary>
    public static async Task<AttachmentSnapshot> CreateAsync(
        Stream source,
        long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _swept, 1) == 0)
        {
            SweepStale(Path.GetTempPath(), StaleAfter, DateTime.UtcNow);
        }

        var path = Path.Combine(Path.GetTempPath(), $"{FilePrefix}{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        var target = new FileStream(path, options);
        try
        {
            await using (target)
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var length = await CopyAsync(source, target, hash, maximumBytes, cancellationToken);
                return new AttachmentSnapshot(path, length, hash.GetHashAndReset().ToImmutableArray());
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    /// <summary>
    /// Removes snapshots a crashed process left behind. A live request holds its snapshot for far less
    /// than the age limit, and readers share delete access, so removal never breaks an open stream.
    /// </summary>
    internal static void SweepStale(string directory, TimeSpan olderThan, DateTime nowUtc)
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, FilePattern))
            {
                try
                {
                    if (nowUtc - File.GetLastWriteTimeUtc(path) >= olderThan)
                    {
                        File.Delete(path);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Another process may own or still be using this file. Leave it for a later sweep.
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An unreadable temporary directory must not fail an attachment.
        }
    }

    public Stream OpenRead()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new FileStream(
            _path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete,
            BufferBytes,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        File.Delete(_path);
        _disposed = true;
    }

    private static async Task<long> CopyAsync(
        Stream source,
        Stream target,
        IncrementalHash hash,
        long maximumBytes,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferBytes);
        try
        {
            var length = 0L;
            while (true)
            {
                var count = await source.ReadAsync(buffer.AsMemory(0, BufferBytes), cancellationToken);
                if (count == 0)
                {
                    if (length == 0)
                    {
                        throw new InvalidDataException("The attachment is empty.");
                    }

                    return length;
                }

                if (count > maximumBytes - length)
                {
                    throw new InvalidDataException("The attachment exceeds the byte limit.");
                }

                hash.AppendData(buffer.AsSpan(0, count));
                await target.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                length += count;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }
}
