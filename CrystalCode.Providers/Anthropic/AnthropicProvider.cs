using Crystal.Chat;
using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Anthropic;

public sealed class AnthropicProvider : IStreamingChatClient, IInputTokenCounter<ChatRequest>, IDisposable
{
    private readonly ProtocolChatClient _client;

    public AnthropicProvider(AnthropicOptions options, HttpClient? httpClient = null)
        : this(options, httpClient, null)
    {
    }

    public AnthropicProvider(
        AnthropicOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders)
        : this(options, httpClient, httpHeaders, null)
    {
    }

    internal AnthropicProvider(
        AnthropicOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders,
        Func<TimeSpan, HttpClient>? createHttpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        _client = new ProtocolChatClient(
            new AnthropicCodec(options.VendorName, options.SummarizeThinking),
            options.ToProtocolOptions(),
            httpClient, httpHeaders, createHttpClient: createHttpClient);
    }

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken = default) =>
        _client.CompleteAsync(request, cancellationToken);

    public IAsyncEnumerable<ChatStreamEvent> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default) =>
        _client.StreamAsync(request, cancellationToken);

    bool IInputTokenCounter<ChatRequest>.CanCountTokens => _client.CanCountTokens;

    Task<int> IInputTokenCounter<ChatRequest>.CountInputTokensAsync(
        ChatRequest request, CancellationToken cancellationToken) =>
        _client.CountInputTokensAsync(request, cancellationToken);

    public void Dispose() => _client.Dispose();
}
