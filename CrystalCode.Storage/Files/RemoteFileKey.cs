using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace CrystalCode.Storage.Files;

/// <summary>Identifies uploaded bytes within a caller-supplied remote authorization scope.</summary>
internal sealed class RemoteFileKey
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public RemoteFileKey(
        RemoteFileHashAlgorithm contentHashAlgorithm,
        ImmutableArray<byte> contentHash,
        string adapter,
        string endpoint,
        string scope,
        ImmutableArray<byte> uploadProfile)
    {
        if (!RemoteFileHashLengths.Accepts(contentHashAlgorithm, contentHash.IsDefault ? 0 : contentHash.Length))
        {
            throw new ArgumentException("The digest length does not match its hash algorithm.", nameof(contentHash));
        }

        if (uploadProfile.IsDefaultOrEmpty || uploadProfile.Length != SHA256.HashSizeInBytes)
        {
            throw new ArgumentException("The upload profile must contain a SHA-256 digest.", nameof(uploadProfile));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(adapter);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);

        ContentHashAlgorithm = contentHashAlgorithm;
        ContentHash = contentHash;
        Adapter = adapter;
        Endpoint = endpoint;
        Scope = scope;
        UploadProfile = uploadProfile;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendInt32(hash, (int)contentHashAlgorithm);
        AppendBytes(hash, contentHash.AsSpan());
        AppendText(hash, adapter);
        AppendText(hash, endpoint);
        AppendText(hash, scope);
        hash.AppendData(uploadProfile.AsSpan());
        LookupKey = hash.GetHashAndReset().ToImmutableArray();
    }

    public ImmutableArray<byte> LookupKey { get; }
    public RemoteFileHashAlgorithm ContentHashAlgorithm { get; }
    public ImmutableArray<byte> ContentHash { get; }
    public string Adapter { get; }
    public string Endpoint { get; }
    public string Scope { get; }
    public ImmutableArray<byte> UploadProfile { get; }

    public override string ToString() => nameof(RemoteFileKey);

    private static void AppendText(IncrementalHash hash, string value) =>
        AppendBytes(hash, Utf8.GetBytes(value));

    private static void AppendBytes(IncrementalHash hash, ReadOnlySpan<byte> bytes)
    {
        AppendInt32(hash, bytes.Length);
        hash.AppendData(bytes);
    }

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        hash.AppendData(bytes);
    }
}
