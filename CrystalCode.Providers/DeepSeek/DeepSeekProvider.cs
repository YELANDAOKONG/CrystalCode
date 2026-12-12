using Crystal.Chat;
using CrystalCode.Providers.Compatible;

namespace CrystalCode.Providers.DeepSeek;

/// <summary>
/// DeepSeek chat adapter for Crystal text-chat contracts.
/// </summary>
public sealed class DeepSeekProvider : IStreamingChatClient, IDisposable
{
    internal const string ReasoningStateFormat = "deepseek.reasoning_content";

    private readonly CompatibleChatClient _client;

    /// <summary>
    /// Initializes a DeepSeek chat adapter.
    /// </summary>
    /// <param name="options">The configured DeepSeek options.</param>
    /// <param name="httpClient">
    /// Optional caller-owned HTTP client. When omitted, the adapter creates and
    /// disposes its own client.
    /// </param>
    public DeepSeekProvider(DeepSeekOptions options, HttpClient? httpClient = null)
        : this(options, httpClient, null)
    {
    }

    public DeepSeekProvider(
        DeepSeekOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders)
        : this(options, httpClient, httpHeaders, null)
    {
    }

    internal DeepSeekProvider(
        DeepSeekOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders,
        Func<TimeSpan, HttpClient>? createHttpClient)
    {
        ArgumentNullException.ThrowIfNull(options);

        _client = new CompatibleChatClient(
            CreateProfile(),
            options.ToCompatibleOptions(),
            httpClient, httpHeaders, createHttpClient: createHttpClient);
    }

    internal static CompatibleProfile CreateProfile() => new(
            vendorName: "DeepSeek",
            chatCompletionsPath: CompatibleWire.ChatCompletionsPath,
            reasoningStateFormat: ReasoningStateFormat,
            writeReasoningContent: true,
            writeThinkingObject: true,
            tokenLimit: CompatibleTokenLimit.MaxTokens,
            faults: new CompatibleFaults(
                typeof(DeepSeekException),
                static (message, statusCode, inner, errorCode, retryAfter, providerMessage) =>
                    new DeepSeekException(message, statusCode, inner, errorCode, retryAfter, providerMessage)));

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
