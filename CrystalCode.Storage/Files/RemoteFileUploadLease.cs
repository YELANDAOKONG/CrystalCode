namespace CrystalCode.Storage.Files;

internal sealed record RemoteFileUploadLease(RemoteFileKey Key, Guid Token)
{
    public override string ToString() => nameof(RemoteFileUploadLease);
}
