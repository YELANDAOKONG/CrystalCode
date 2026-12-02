using System.Text.Json;

using CrystalCode.Providers.Compatible;
using CrystalCode.Providers.Protocol;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Ollama;

public sealed record OllamaOptions
{
    public OllamaOptions(
        string model,
        Uri? baseUri = null,
        string? apiKey = null,
        int? maxTokens = null,
        string? vendorName = null,
        TimeSpan? requestTimeout = null,
        string? serviceTier = null,
        string? speed = null,
        JsonElement? modelOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (modelOptions is { } configured)
        {
            ModelOptionsGuard.RequireNone(configured);
        }



        if (maxTokens is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTokens));
        }

        if (requestTimeout is { Ticks: <= 0 })
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));
        }

        Model = model;
        BaseUri = CompatibleWire.NormalizeBaseUri(baseUri ?? new Uri("http://localhost:11434/"));
        ApiKey = string.IsNullOrWhiteSpace(apiKey) ? string.Empty : apiKey.Trim();
        MaxTokens = maxTokens;
        VendorName = string.IsNullOrWhiteSpace(vendorName) ? "Ollama" : vendorName.Trim();
        RequestTimeout = requestTimeout ?? TimeSpan.FromMinutes(10);
        ServiceTier = string.IsNullOrWhiteSpace(serviceTier) ? null : serviceTier.Trim();
        Speed = string.IsNullOrWhiteSpace(speed) ? null : speed.Trim();
        ProcessingSlots.RequireAbsent(ServiceTier, Speed, VendorName);
    }

    public string Model { get; }
    public Uri BaseUri { get; }
    public string ApiKey { get; }
    public int? MaxTokens { get; }
    public string VendorName { get; }
    public TimeSpan RequestTimeout { get; }

    public string? ServiceTier { get; }

    public string? Speed { get; }

    public Func<ProviderRequestContext>? RequestContext { get; init; }

    /// <summary>
    /// Gets the operator's JSON object merged into every request body after the
    /// adapter writes it. A null value removes a field.
    /// </summary>
    public JsonElement? RequestBody { get; init; }

    internal ProtocolOptions ToProtocolOptions() =>
        new(
            ApiKey,
            Model,
            BaseUri,
            MaxTokens,
            RequestTimeout,
            VendorName,
            ServiceTier,
            Speed)
        {
            RequestContext = RequestContext,
            RequestBody = RequestBody
        };

    public override string ToString() => nameof(OllamaOptions);
}
