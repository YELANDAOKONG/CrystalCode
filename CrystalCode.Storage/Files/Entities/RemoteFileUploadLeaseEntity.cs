namespace CrystalCode.Storage.Files.Entities;

internal sealed class RemoteFileUploadLeaseEntity
{
    public required byte[] LookupKey { get; init; }
    public Guid Token { get; set; }
    public long LeaseUntilUtc { get; set; }
}
