namespace CrystalCode.Storage.Files.Entities;

internal sealed class RemoteFileReferenceEntity
{
    public required byte[] LookupKey { get; init; }
    public required RemoteFileHashAlgorithm ContentHashAlgorithm { get; init; }
    public required byte[] ContentHash { get; init; }
    public required long ContentBytes { get; init; }
    public required string Adapter { get; init; }
    public required string Endpoint { get; init; }
    public required string Scope { get; init; }
    public required byte[] UploadProfile { get; init; }
    public required byte[] Handle { get; init; }
    public required Guid EntryToken { get; init; }
    public required long RecordedUtc { get; init; }
    public long? RemoteExpiresUtc { get; init; }
    public required long ReuseUntilUtc { get; init; }
}
