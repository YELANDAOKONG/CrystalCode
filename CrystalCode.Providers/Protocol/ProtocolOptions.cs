using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Protocol;

internal sealed record ProtocolOptions(
    string ApiKey,
    string Model,
    Uri BaseUri,
    int? MaxTokens,
    TimeSpan RequestTimeout,
    string VendorName,
    string? ServiceTier = null,
    string? Speed = null)
{
    public Func<ProviderRequestContext>? RequestContext { get; init; }

    public ProviderRequestContext? ActiveRequest { get; init; }

    public System.Text.Json.JsonElement? RequestBody { get; init; }
}
