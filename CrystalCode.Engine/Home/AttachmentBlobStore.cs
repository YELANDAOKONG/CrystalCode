using System.Collections.Immutable;
using System.Security.Cryptography;

using CrystalCode.Engine.Files;
using CrystalCode.Engine.Files.Interfaces;
using CrystalCode.Engine.Configuration;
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

    public string Store(ReadOnlySpan<byte> data, string mimeType)
    {
        if (data.IsEmpty || data.Length > ResourceFile.MaximumBytes)
        {
            throw new InvalidDataException("Attachment data must be between 1 byte and 20 MiB.");
        }

        if (!string.Equals(ResourceFile.DetectMimeType(ResourceKinds.FromAttachmentMimeType(mimeType), data), mimeType, StringComparison.Ordinal))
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

        if (TryLoad(hash, mimeType, out _))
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
    public IAttachmentContent? ReadAttachment(string? hash, string mimeType, long maximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        var limit = Math.Min(maximumBytes, ResourceFile.MaximumBytes);
        return hash is not null && TryLoad(hash, mimeType, limit, out var bytes)
            ? new StoredAttachmentContent(bytes, Convert.FromHexString(hash).ToImmutableArray())
            : null;
    }

    public bool TryLoad(string? hash, string mimeType, out byte[] data) =>
        TryLoad(hash, mimeType, ResourceFile.MaximumBytes, out data);

    private bool TryLoad(string? hash, string mimeType, long maximumBytes, out byte[] data)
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
                || !string.Equals(
                    ResourceFile.DetectMimeType(ResourceKinds.FromAttachmentMimeType(mimeType), bytes),
                    mimeType,
                    StringComparison.Ordinal))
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
