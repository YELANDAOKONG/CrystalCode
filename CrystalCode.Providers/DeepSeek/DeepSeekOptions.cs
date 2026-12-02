using System.Text.Json;

using CrystalCode.Providers.Compatible;
using CrystalCode.Providers.Protocol;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.DeepSeek;

/// <summary>
/// Configures one DeepSeek chat adapter instance.
/// </summary>
public sealed record DeepSeekOptions
{
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Initializes DeepSeek adapter options.
    /// </summary>
    /// <param name="apiKey">The DeepSeek API key.</param>
    /// <param name="model">The configured DeepSeek model identifier.</param>
    /// <param name="baseUri">
    /// The API base URI. Defaults to <c>https://api.deepseek.com/</c>.
    /// </param>
    /// <param name="maxTokens">Optional positive maximum output-token count.</param>
    /// <param name="requestTimeout">
    /// Timeout applied when this adapter creates its own <see cref="HttpClient"/>.
    /// </param>
    public DeepSeekOptions(
        string apiKey,
        string model,
        Uri? baseUri = null,
        int? maxTokens = null,
        TimeSpan? requestTimeout = null,
        string? serviceTier = null,
        string? speed = null,
        JsonElement? modelOptions = null)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        if (baseUri is { IsAbsoluteUri: false })
        {
            throw new ArgumentException("Base URI must be absolute.", nameof(baseUri));
        }

        if (modelOptions is { } configured)
        {
            ModelOptionsGuard.RequireNone(configured);
        }



        if (maxTokens is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxTokens),
                maxTokens,
                "Maximum token count must be positive.");
        }

        if (requestTimeout is { Ticks: <= 0 })
        {
            throw new ArgumentOutOfRangeException(
                nameof(requestTimeout),
                requestTimeout,
                "Request timeout must be positive.");
        }

        ApiKey = apiKey;
        Model = model;
        BaseUri = CompatibleWire.NormalizeBaseUri(baseUri ?? new Uri("https://api.deepseek.com/"));
        MaxTokens = maxTokens;
        RequestTimeout = requestTimeout ?? DefaultRequestTimeout;
        ServiceTier = string.IsNullOrWhiteSpace(serviceTier) ? null : serviceTier.Trim();
        Speed = string.IsNullOrWhiteSpace(speed) ? null : speed.Trim();
        ProcessingSlots.RequireAbsent(ServiceTier, Speed, "DeepSeek");
    }

    /// <inheritdoc />
    public override string ToString() => nameof(DeepSeekOptions);

    /// <summary>
    /// Gets the API key.
    /// </summary>
    public string ApiKey { get; }

    /// <summary>
    /// Gets the configured model identifier.
    /// </summary>
    public string Model { get; }

    /// <summary>
    /// Gets the API base URI.
    /// </summary>
    public Uri BaseUri { get; }

    /// <summary>
    /// Gets the optional maximum output-token count.
    /// </summary>
    public int? MaxTokens { get; }

    /// <summary>
    /// Gets the timeout used for an adapter-owned HTTP client.
    /// </summary>
    public TimeSpan RequestTimeout { get; }

    public string? ServiceTier { get; }

    public string? Speed { get; }

    public Func<ProviderRequestContext>? RequestContext { get; init; }

    /// <summary>
    /// Gets the operator's JSON object merged into every request body after the
    /// adapter writes it. A null value removes a field.
    /// </summary>
    public JsonElement? RequestBody { get; init; }

    internal CompatibleOptions ToCompatibleOptions() =>
        new(
            ApiKey,
            Model,
            BaseUri,
            MaxTokens,
            RequestTimeout,
            organization: null,
            project: null,
            serviceTier: ServiceTier,
            speed: Speed)
        {
            RequestContext = RequestContext,
            RequestBody = RequestBody
        };
}
