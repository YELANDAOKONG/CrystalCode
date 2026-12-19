using Crystal.Multimodal.Chat;
using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Anthropic;

/// <summary>Anthropic Messages adapter with typed image input.</summary>
public sealed class AnthropicMultimodalProvider
    : IStreamingMultimodalChatClient, IInputTokenCounter<MultimodalChatRequest>, IDisposable
{
    private readonly ProtocolMultimodalChatClient _client;

    public AnthropicMultimodalProvider(AnthropicOptions options, HttpClient? httpClient = null)
        : this(options, httpClient, null)
    {
    }

    public AnthropicMultimodalProvider(
        AnthropicOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders)
        : this(options, httpClient, httpHeaders, null)
    {
    }

    internal AnthropicMultimodalProvider(
        AnthropicOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders,
        Func<TimeSpan, HttpClient>? createHttpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        _client = new ProtocolMultimodalChatClient(
            new AnthropicMultimodalCodec(
                options.VendorName,
                options.SummarizeThinking,
                options.BaseUri.Host.Equals("api.anthropic.com", StringComparison.OrdinalIgnoreCase)),
            options.ToProtocolOptions(),
            httpClient, httpHeaders, createHttpClient: createHttpClient);
    }

    public MultimodalChatCapabilities Capabilities => _client.Capabilities;

    internal int MeasureRequest(MultimodalChatRequest request, bool stream) => _client.MeasureRequest(request, stream);

    public Task<MultimodalChatResponse> CompleteAsync(
        MultimodalChatRequest request,
        CancellationToken cancellationToken = default) =>
        _client.CompleteAsync(request, cancellationToken);

    public IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request,
        CancellationToken cancellationToken = default) =>
        _client.StreamAsync(request, cancellationToken);

    bool IInputTokenCounter<MultimodalChatRequest>.CanCountTokens => _client.CanCountTokens;

    Task<int> IInputTokenCounter<MultimodalChatRequest>.CountInputTokensAsync(
        MultimodalChatRequest request, CancellationToken cancellationToken) =>
        _client.CountInputTokensAsync(request, cancellationToken);

    public void Dispose() => _client.Dispose();
}
