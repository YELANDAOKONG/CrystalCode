using CrystalCode.Engine.Configuration;

namespace CrystalCode.Connections.Files;

/// <summary>Optional uploads supplement each provider's mandatory size and request limits.</summary>
internal readonly record struct FileUploadPolicy(int? Threshold)
{
    public static FileUploadPolicy From(ProviderDefinition provider) => new(provider.FileUploadStrategy switch
    {
        "always" => 1,
        "largeOnly" => null,
        _ => provider.FileUploadThreshold
    });

    public bool ShouldUpload(long? bytes) => bytes >= Threshold;
}
