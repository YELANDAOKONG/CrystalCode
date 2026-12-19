using Crystal.Multimodal.Chat;
using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Gemini;

public sealed class GeminiMultimodalProvider : IStreamingMultimodalChatClient, IInputTokenCounter<MultimodalChatRequest>, IDisposable
{
    internal const int InlineRequestLimit = 100_000_000;
    private readonly ProtocolMultimodalChatClient _client;

    public GeminiMultimodalProvider(GeminiOptions options, HttpClient? httpClient = null)
        : this(options, httpClient, null)
    {
    }

    public GeminiMultimodalProvider(
        GeminiOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders)
        : this(options, httpClient, httpHeaders, null)
    {
    }

    internal GeminiMultimodalProvider(
        GeminiOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders,
        Func<TimeSpan, HttpClient>? createHttpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        _client = new ProtocolMultimodalChatClient(
            new GeminiMultimodalCodec(options.Model),
            options.ToProtocolOptions(),
            httpClient, httpHeaders,
            options.BaseUri.IdnHost == "generativelanguage.googleapis.com" ? InlineRequestLimit : null,
            createHttpClient: createHttpClient);
    }

    public MultimodalChatCapabilities Capabilities => _client.Capabilities;

    public Task<MultimodalChatResponse> CompleteAsync(
        MultimodalChatRequest request,
        CancellationToken cancellationToken = default) =>
        _client.CompleteAsync(request, cancellationToken);

    internal Task<MultimodalChatResponse?> CompleteIfRequestFitsAsync(
        MultimodalChatRequest request, int maximumBytes, CancellationToken cancellationToken) =>
        _client.CompleteIfRequestFitsAsync(request, maximumBytes, cancellationToken);

    internal int MeasureRequest(MultimodalChatRequest request, bool stream) => _client.MeasureRequest(request, stream);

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
