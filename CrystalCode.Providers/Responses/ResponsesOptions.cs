using System.Text.Json;

using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Compatible;
using CrystalCode.Providers.Protocol;

namespace CrystalCode.Providers.Responses;

public sealed record ResponsesOptions
{
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromMinutes(10);

    public ResponsesOptions(
        string apiKey,
        string model,
        Uri baseUri,
        int? maxTokens = null,
        string? vendorName = null,
        TimeSpan? requestTimeout = null,
        string? serviceTier = null,
        string? speed = null,
        IReadOnlyList<TextToolBinding>? textTools = null,
        JsonElement? modelOptions = null,
        ResponsesRequestShape? requestShape = null)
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
        VendorName = string.IsNullOrWhiteSpace(vendorName) ? "OpenAI Responses" : vendorName.Trim();
        RequestTimeout = requestTimeout ?? DefaultRequestTimeout;
        ServiceTier = string.IsNullOrWhiteSpace(serviceTier) ? null : serviceTier.Trim();
        Speed = string.IsNullOrWhiteSpace(speed) ? null : speed.Trim();
        ProcessingSlots.RequireSharedOrEmpty(ServiceTier, Speed, VendorName);
        TextTools = textTools is { Count: > 0 } ? [.. textTools] : [];
        RequestShape = requestShape ?? new ResponsesRequestShape();
    }

    /// <summary>
    /// Gets the switches that adapt the request to an endpoint.
    /// </summary>
    public ResponsesRequestShape RequestShape { get; }

    public Func<ProviderRequestContext>? RequestContext { get; init; }

    /// <summary>
    /// Gets the operator's JSON object merged into every request body after the
    /// adapter writes it. A null value removes a field.
    /// </summary>
    public JsonElement? RequestBody { get; init; }

    public string ApiKey { get; }
    public string Model { get; }
    public Uri BaseUri { get; }
    public int? MaxTokens { get; }
    public string VendorName { get; }
    public TimeSpan RequestTimeout { get; }

    public string? ServiceTier { get; }

    public string? Speed { get; }

    /// <summary>
    /// Tools offered to the model as free-form custom tools. Each one still
    /// reaches the host as a JSON tool.
    /// </summary>
    public IReadOnlyList<TextToolBinding> TextTools { get; }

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
            TokenCounting = TokenCounting ? TokenCountProtocol.Responses : null,
            RequestBody = RequestBody
        };
}
