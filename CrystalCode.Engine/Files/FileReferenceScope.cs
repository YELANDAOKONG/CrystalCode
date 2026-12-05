using System.Collections.Immutable;

namespace CrystalCode.Engine.Files;

/// <summary>The non-secret namespace and upload profile for a persistable remote file reference.</summary>
internal sealed record FileReferenceScope(
    string Adapter,
    string Endpoint,
    string AuthorizationScope,
    ImmutableArray<byte> UploadProfile)
{
    public override string ToString() => nameof(FileReferenceScope);
}
