namespace CrystalCode.Storage.Files;

/// <summary>Defines the digest lengths accepted by the key and the SQLite model.</summary>
internal static class RemoteFileHashLengths
{
    private static readonly Dictionary<RemoteFileHashAlgorithm, (int Bytes, bool Extendable)> Lengths = new()
    {
        [RemoteFileHashAlgorithm.Sha224] = (28, false),
        [RemoteFileHashAlgorithm.Sha256] = (32, false),
        [RemoteFileHashAlgorithm.Sha384] = (48, false),
        [RemoteFileHashAlgorithm.Sha512] = (64, false),
        [RemoteFileHashAlgorithm.Sha512_224] = (28, false),
        [RemoteFileHashAlgorithm.Sha512_256] = (32, false),
        [RemoteFileHashAlgorithm.Sha3_224] = (28, false),
        [RemoteFileHashAlgorithm.Sha3_256] = (32, false),
        [RemoteFileHashAlgorithm.Sha3_384] = (48, false),
        [RemoteFileHashAlgorithm.Sha3_512] = (64, false),
        // Long enough to retain the collision resistance of each SHAKE function.
        [RemoteFileHashAlgorithm.Shake128] = (32, true),
        [RemoteFileHashAlgorithm.Shake256] = (64, true)
    };

    public static bool Accepts(RemoteFileHashAlgorithm contentHashAlgorithm, int length)
    {
        if (!Lengths.TryGetValue(contentHashAlgorithm, out var rule))
        {
            throw new ArgumentOutOfRangeException(nameof(contentHashAlgorithm));
        }

        return rule.Extendable ? length >= rule.Bytes : length == rule.Bytes;
    }

    public static string CheckConstraint { get; } = string.Join(" OR ", Lengths
        .OrderBy(pair => pair.Key)
        .Select(pair => FormattableString.Invariant(
            $"(ContentHashAlgorithm = {(int)pair.Key} AND length(ContentHash) {(pair.Value.Extendable ? ">=" : "=")} {pair.Value.Bytes})")));
}
