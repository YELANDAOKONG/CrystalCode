namespace CrystalCode.Storage.Files;

internal enum RemoteFileHashAlgorithm
{
    Sha256 = 1,
    Sha224 = 2,
    Sha384 = 3,
    Sha512 = 4,
    Sha512_224 = 5,
    Sha512_256 = 6,
    Sha3_224 = 7,
    Sha3_256 = 8,
    Sha3_384 = 9,
    Sha3_512 = 10,
    Shake128 = 11,
    Shake256 = 12
}
