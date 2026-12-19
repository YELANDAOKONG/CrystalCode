using Crystal.Multimodal.Chat;
using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Responses;

public sealed class ResponsesMultimodalProvider
    : IStreamingMultimodalChatClient, IInputTokenCounter<MultimodalChatRequest>, IDisposable
{
    private readonly ProtocolMultimodalChatClient _client;

    public ResponsesMultimodalProvider(ResponsesOptions options, HttpClient? httpClient = null)
        : this(options, httpClient, null)
    {
    }

    public ResponsesMultimodalProvider(
        ResponsesOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders)
        : this(options, httpClient, httpHeaders, null)
    {
    }

    internal ResponsesMultimodalProvider(
        ResponsesOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders,
        Func<TimeSpan, HttpClient>? createHttpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        _client = new ProtocolMultimodalChatClient(
            new ResponsesMultimodalCodec(
                options.VendorName,
                options.TextTools,
                options.RequestShape,
                MediaTypes.IsOpenAIEndpoint(options.BaseUri)),
            options.ToProtocolOptions(),
            httpClient, httpHeaders, createHttpClient: createHttpClient);
    }

    public MultimodalChatCapabilities Capabilities => _client.Capabilities;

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
