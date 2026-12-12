using Crystal.Chat;
using CrystalCode.Providers.Compatible;

namespace CrystalCode.Providers.OpenAI;

/// <summary>
/// OpenAI Chat Completions adapter for Crystal text-chat contracts.
/// </summary>
public sealed class OpenAIProvider : IStreamingChatClient, IDisposable
{
    internal const string ReasoningStateFormat = "openai.reasoning_content";

    private readonly CompatibleChatClient _client;

    /// <summary>
    /// Initializes an OpenAI chat adapter.
    /// </summary>
    /// <param name="options">The configured OpenAI options.</param>
    /// <param name="httpClient">
    /// Optional caller-owned HTTP client. When omitted, the adapter creates and
    /// disposes its own client.
    /// </param>
    public OpenAIProvider(OpenAIOptions options, HttpClient? httpClient = null)
        : this(options, httpClient, null)
    {
    }

    public OpenAIProvider(
        OpenAIOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders)
        : this(options, httpClient, httpHeaders, null)
    {
    }

    internal OpenAIProvider(
        OpenAIOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders,
        Func<TimeSpan, HttpClient>? createHttpClient)
    {
        ArgumentNullException.ThrowIfNull(options);

        _client = new CompatibleChatClient(CreateProfile(options), options.ToCompatibleOptions(), httpClient, httpHeaders, createHttpClient: createHttpClient);
    }

    internal static CompatibleProfile CreateProfile(OpenAIOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new CompatibleProfile(
            vendorName: options.VendorName,
            chatCompletionsPath: CompatibleWire.ChatCompletionsPath,
            reasoningStateFormat: ReasoningStateFormat,
            writeReasoningContent: options.ReplayReasoningContent,
            writeThinkingObject: false,
            tokenLimit: options.UseMaxCompletionTokens
                ? CompatibleTokenLimit.MaxCompletionTokens
                : CompatibleTokenLimit.MaxTokens,
            processing: CompatibleProcessing.SharedServiceTier,
            requireAssistantContent: options.RequireAssistantContent,
            faults: new CompatibleFaults(
                typeof(OpenAIException),
                static (message, statusCode, inner, errorCode, retryAfter, providerMessage) =>
                    new OpenAIException(message, statusCode, inner, errorCode, retryAfter, providerMessage)))
        {
            ReservedHeaders = [CompatibleWire.OrganizationHeader, CompatibleWire.ProjectHeader]
        };
    }

    /// <inheritdoc />
    public Task<ChatResponse> CompleteAsync(
        ChatRequest request,
        CancellationToken cancellationToken = default)
    {
        return _client.CompleteAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    public IAsyncEnumerable<ChatStreamEvent> StreamAsync(
        ChatRequest request,
        CancellationToken cancellationToken = default)
    {
        return _client.StreamAsync(request, cancellationToken);
    }

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();
}
