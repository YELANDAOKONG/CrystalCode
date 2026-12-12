using System.Collections.Immutable;
using System.Security.Cryptography;

using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Files;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Home;

/// <summary>Stores validated session attachments as immutable content-addressed files.</summary>
internal sealed class AttachmentBlobStore
{
    private readonly CrystalHome _home;

    public AttachmentBlobStore(CrystalHome home)
    {
        ArgumentNullException.ThrowIfNull(home);
        _home = home;
    }

    public string Store(ResourceKind kind, ReadOnlySpan<byte> data, string mimeType)
    {
        if (data.IsEmpty || data.Length > ResourceKinds.SessionStorageLimit(kind))
        {
            throw new InvalidDataException("Attachment data is outside the session media size limit.");
        }

        if (!ResourceFile.MatchesMimeType(kind, mimeType, data))
        {
            throw new InvalidDataException("Attachment MIME type does not match its content.");
        }

        var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var path = Path.Combine(_home.MediaDirectory, hash);
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_home.MediaDirectory);
        }
        else
        {
            Directory.CreateDirectory(
                _home.MediaDirectory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        if (HasContent(path, hash, data.Length))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            return hash;
        }

        AtomicFile.Write(path, data, ownerOnly: true);
        return hash;
    }

    /// <summary>Loads the bytes for an authorized saved attachment without creating a temporary file.</summary>
    public IAttachmentContent? ReadAttachment(ResourceKind kind, string? hash, string mimeType, long maximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        var limit = Math.Min(maximumBytes, ResourceKinds.SessionStorageLimit(kind));
        return hash is not null && TryLoad(kind, hash, mimeType, limit, out var bytes)
            ? new StoredAttachmentContent(bytes, Convert.FromHexString(hash).ToImmutableArray())
            : null;
    }

    public bool TryLoad(ResourceKind kind, string? hash, string mimeType, out byte[] data) =>
        TryLoad(kind, hash, mimeType, ResourceKinds.SessionStorageLimit(kind), out data);

    private static bool HasContent(string path, string hash, int length)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            using var stream = File.OpenRead(path);
            return stream.Length == length && Convert.ToHexString(SHA256.HashData(stream))
                .Equals(hash, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool TryLoad(ResourceKind kind, string? hash, string mimeType, long maximumBytes, out byte[] data)
    {
        data = [];
        if (hash is not { Length: 64 }
            || !hash.All(static character => character is >= '0' and <= '9'
                or >= 'a' and <= 'f'))
        {
            return false;
        }

        var path = Path.Combine(_home.MediaDirectory, hash);
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.SequentialScan);
            var length = stream.Length;
            if (length <= 0 || length > maximumBytes)
            {
                return false;
            }

            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1
                || !string.Equals(
                    Convert.ToHexString(SHA256.HashData(bytes)),
                    hash,
                    StringComparison.OrdinalIgnoreCase)
                || !ResourceFile.MatchesMimeType(kind, mimeType, bytes))
            {
                return false;
            }

            data = bytes;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
