using System.Text.Json;

using CrystalCode.Providers.Compatible;
using CrystalCode.Providers.Protocol;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Anthropic;

public sealed record AnthropicOptions
{
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromMinutes(10);

    public AnthropicOptions(
        string apiKey,
        string model,
        Uri baseUri,
        int? maxTokens = null,
        string? vendorName = null,
        TimeSpan? requestTimeout = null,
        bool summarizeThinking = true,
        string? serviceTier = null,
        string? speed = null,
        JsonElement? modelOptions = null)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        ArgumentNullException.ThrowIfNull(baseUri);
        if (!baseUri.IsAbsoluteUri)
        {
            throw new ArgumentException("Base URI must be absolute.", nameof(baseUri));
        }

        if (modelOptions is { } configured)
        {
            ModelOptionsGuard.RequireNone(configured);
        }



        if (maxTokens is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxTokens), maxTokens, "Maximum token count must be positive.");
        }

        if (requestTimeout is { Ticks: <= 0 })
        {
            throw new ArgumentOutOfRangeException(nameof(requestTimeout), requestTimeout, "Request timeout must be positive.");
        }

        ApiKey = apiKey;
        Model = model;
        BaseUri = CompatibleWire.NormalizeBaseUri(baseUri);
        MaxTokens = maxTokens;
        VendorName = string.IsNullOrWhiteSpace(vendorName) ? "Anthropic" : vendorName.Trim();
        RequestTimeout = requestTimeout ?? DefaultRequestTimeout;
        SummarizeThinking = summarizeThinking;
        ServiceTier = string.IsNullOrWhiteSpace(serviceTier) ? null : serviceTier.Trim();
        Speed = string.IsNullOrWhiteSpace(speed) ? null : speed.Trim();
    }

    public string ApiKey { get; }
    public string Model { get; }
    public Uri BaseUri { get; }
    public int? MaxTokens { get; }
    public string VendorName { get; }
    public TimeSpan RequestTimeout { get; }

    /// <summary>
    /// Gets whether a turned-on thinking block asks for summarized text.
    /// False leaves the Anthropic <c>display</c> field off.
    /// </summary>
    public bool SummarizeThinking { get; }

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
            TokenCounting = TokenCounting ? TokenCountProtocol.Anthropic : null,
            RequestBody = RequestBody
        };
}
