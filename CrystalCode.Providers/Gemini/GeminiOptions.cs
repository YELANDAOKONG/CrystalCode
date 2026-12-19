using System.Text.Json;

using CrystalCode.Providers.Compatible;
using CrystalCode.Providers.Protocol;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Gemini;

public sealed record GeminiOptions
{
    public GeminiOptions(
        string apiKey,
        string model,
        Uri? baseUri = null,
        int? maxTokens = null,
        string? vendorName = null,
        TimeSpan? requestTimeout = null,
        string? serviceTier = null,
        string? speed = null,
        JsonElement? modelOptions = null)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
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

        ApiKey = apiKey;
        Model = model;
        BaseUri = CompatibleWire.NormalizeBaseUri(
            baseUri ?? new Uri("https://generativelanguage.googleapis.com/v1beta/"));
        MaxTokens = maxTokens;
        VendorName = string.IsNullOrWhiteSpace(vendorName) ? "Gemini" : vendorName.Trim();
        RequestTimeout = requestTimeout ?? TimeSpan.FromMinutes(10);
        ServiceTier = string.IsNullOrWhiteSpace(serviceTier) ? null : serviceTier.Trim();
        Speed = string.IsNullOrWhiteSpace(speed) ? null : speed.Trim();
        ProcessingSlots.RejectSpeed(Speed, VendorName);
    }

    public string ApiKey { get; }
    public string Model { get; }
    public Uri BaseUri { get; }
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

    internal bool TokenCounting { get; init; }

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
            TokenCounting = TokenCounting ? TokenCountProtocol.Gemini : null,
            RequestBody = RequestBody
        };

    public override string ToString() => nameof(GeminiOptions);
}
