using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

using Crystal.Multimodal.Chat;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Compatible;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Protocol;

internal sealed class ProtocolMultimodalChatClient
    : IStreamingMultimodalChatClient, IDisposable
{
    private readonly IMultimodalProtocolCodec _codec;
    private readonly ProtocolOptions _options;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly IReadOnlyDictionary<string, string> _httpHeaders;
    private readonly int? _maximumRequestBytes;

    public ProtocolMultimodalChatClient(
        IMultimodalProtocolCodec codec,
        ProtocolOptions options,
        HttpClient? httpClient,
        IReadOnlyDictionary<string, string>? httpHeaders = null,
        int? maximumRequestBytes = null,
        Func<TimeSpan, HttpClient>? createHttpClient = null)
    {
        ArgumentNullException.ThrowIfNull(codec);
        ArgumentNullException.ThrowIfNull(options);
        _codec = codec;
        _options = options;
        _maximumRequestBytes = maximumRequestBytes;
        _httpHeaders = RequestHeaders.Validate(httpHeaders, codec.ReservedHeaders);
        if (httpClient is null)
        {
            _httpClient = createHttpClient?.Invoke(options.RequestTimeout) ?? new HttpClient { Timeout = options.RequestTimeout };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
        }
    }

    public MultimodalChatCapabilities Capabilities => _codec.Capabilities;

    public async Task<MultimodalChatResponse> CompleteAsync(
        MultimodalChatRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var tracking = new ProtocolRequestTracking(_options.RequestContext, request.Reasoning, _codec.CreateRequestUsageReader());
        if (_codec.StreamCompletionReader is { } readCompletion)
        {
            var streamedBody = WriteRequest(tracking, request, stream: true);
            using var streamedResponse = await SendAsync(tracking, streamedBody, stream: true, cancellationToken)
                .ConfigureAwait(false);
            return await ProtocolStream.ReadCompletionAsync(streamedResponse.Content, _options.VendorName,
                readCompletion, (message, code, inner) => _codec.CreateException(
                    message, errorCode: code, innerException: inner), tracking.Observe, cancellationToken)
                .ConfigureAwait(false);
        }

        var body = WriteRequest(tracking, request, stream: false);
        return await SendCompletionAsync(tracking, body, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<MultimodalChatResponse?> CompleteIfRequestFitsAsync(
        MultimodalChatRequest request, int maximumBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        using var tracking = new ProtocolRequestTracking(_options.RequestContext, request.Reasoning, _codec.CreateRequestUsageReader());
        var body = EncodeRequest(tracking, request, stream: false);
        return body.Length <= maximumBytes
            ? await SendCompletionAsync(tracking, body, cancellationToken).ConfigureAwait(false)
            : null;
    }

    internal int MeasureRequest(MultimodalChatRequest request, bool stream)
    {
        using var tracking = new ProtocolRequestTracking(_options.RequestContext, request.Reasoning, _codec.CreateRequestUsageReader());
        return EncodeRequest(tracking, request, stream).Length;
    }

    private async Task<MultimodalChatResponse> SendCompletionAsync(
        ProtocolRequestTracking tracking, byte[] body, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(tracking, body, stream: false, cancellationToken)
            .ConfigureAwait(false);
        var payload = await response.Content.ReadAsStringAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            using var document = JsonDocument.Parse(payload);
            tracking.Observe(document.RootElement);
            return _codec.ReadResponse(document.RootElement);
        }
        catch (JsonException exception)
        {
            throw _codec.CreateException(
                $"{_options.VendorName} response was not valid JSON.",
                innerException: exception);
        }
    }

    public async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var tracking = new ProtocolRequestTracking(_options.RequestContext, request.Reasoning, _codec.CreateRequestUsageReader());
        var body = WriteRequest(tracking, request, stream: true);
        using var response = await SendAsync(tracking, body, stream: true, cancellationToken)
            .ConfigureAwait(false);
        await using var content = await response.Content.ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var reader = new StreamReader(content, Encoding.UTF8);
        var parser = _codec.CreateStreamParser();
        await foreach (var data in ProtocolStream.ReadDataAsync(
            reader,
            _codec.UsesJsonLines,
            _options.VendorName,
            (message, code, inner) => _codec.CreateException(
                message,
                innerException: inner,
                errorCode: code),
            tracking.Observe,
            cancellationToken).ConfigureAwait(false))
        {
            IReadOnlyList<MultimodalChatStreamEvent> events;
            try
            {
                using var document = JsonDocument.Parse(data);
                tracking.Observe(document.RootElement);
                events = parser.Parse(document.RootElement);
            }
            catch (JsonException exception)
            {
                throw _codec.CreateException(
                    $"{_options.VendorName} stream contained invalid JSON.",
                    innerException: exception);
            }

            foreach (var streamEvent in events)
            {
                yield return streamEvent;
            }
        }

        if (!parser.IsComplete)
        {
            throw _codec.CreateException(
                $"{_options.VendorName} stream ended before the candidate completed.");
        }
    }

    internal bool CanCountTokens => _options.TokenCounting is not null;

    internal Task<int> CountInputTokensAsync(MultimodalChatRequest request, CancellationToken cancellationToken) =>
        ProtocolTokenCounter.CountAsync(_codec, _options, _httpClient, _httpHeaders, request, cancellationToken, _maximumRequestBytes);

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private byte[] WriteRequest(ProtocolRequestTracking tracking, MultimodalChatRequest request, bool stream)
    {
        var body = EncodeRequest(tracking, request, stream);
        if (body.Length > _maximumRequestBytes)
        {
            throw _codec.CreateException("The model request is too large. Trim older attachments or reduce the input.", statusCode: 413);
        }

        return body;
    }

    private byte[] EncodeRequest(ProtocolRequestTracking tracking, MultimodalChatRequest request, bool stream) =>
        RequestBodyOverlay.Apply(_codec.WriteRequest(tracking.Bind(_options), request, stream), _options.RequestBody, tracking.NativeTools);

    private async Task<HttpResponseMessage> SendAsync(
        ProtocolRequestTracking tracking,
        byte[] body,
        bool stream,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            new Uri(_options.BaseUri, _codec.GetPath(stream)))
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
        {
            CharSet = "utf-8"
        };
        request.Headers.UserAgent.ParseAdd(CompatibleWire.UserAgent);
        request.Headers.Accept.Add(
            new MediaTypeWithQualityHeaderValue(
                stream && _codec.UsesJsonLines
                    ? "application/x-ndjson"
                    : stream ? "text/event-stream" : "application/json"));
        _codec.AddHeaders(request, _options.ApiKey);
        _codec.AddRequestHeaders(request, tracking.Bind(_options));

        RequestHeaders.Apply(request, _httpHeaders);
        tracking.DescribeHttpRequest(request, stream, multimodal: true);

        cancellationToken.ThrowIfCancellationRequested();
        HttpResponseMessage? response = null;
        try
        {
            response = await _httpClient.SendAsync(
                request,
                stream
                    ? HttpCompletionOption.ResponseHeadersRead
                    : HttpCompletionOption.ResponseContentRead,
                cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            var bodyText = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            var (code, providerMessage) = CompatibleWire.ReadError(bodyText, tracking.Observe);
            providerMessage = string.IsNullOrWhiteSpace(providerMessage)
                ? CompatibleWire.DescribeBody(bodyText)
                : providerMessage;
            var status = (int)response.StatusCode;
            var message = code is null
                ? $"{_options.VendorName} request failed (HTTP {status})."
                : $"{_options.VendorName} request failed (HTTP {status}, code: {code}).";
            if (string.IsNullOrWhiteSpace(providerMessage))
            {
                providerMessage = CompatibleWire.DescribeBody(bodyText);
            }

            if (!string.IsNullOrWhiteSpace(providerMessage))
            {
                message += $" {providerMessage}";
            }

            throw _codec.CreateException(
                message,
                status,
                errorCode: code,
                retryAfter: CompatibleRetryAfter.Read(response.Headers),
                providerMessage: providerMessage);
        }
        catch (OperationCanceledException)
        {
            response?.Dispose();
            throw;
        }
        catch (ChatProviderException)
        {
            response?.Dispose();
            throw;
        }
        catch (Exception exception) when (exception is not ChatProviderException)
        {
            response?.Dispose();
            throw _codec.CreateException(
                TransportFailure.Describe(
                    $"{_options.VendorName} request failed.",
                    exception),
                innerException: exception);
        }
        finally
        {
            tracking.RecordAttempts(request);
        }
    }
}
