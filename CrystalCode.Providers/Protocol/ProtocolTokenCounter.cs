using System.Net.Http.Headers;
using System.Text.Json;

using CrystalCode.Providers.Compatible;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Protocol;

internal static class ProtocolTokenCounter
{
    public static async Task<int> CountAsync<TRequest>(
        IProtocolRequestCodec<TRequest> codec,
        ProtocolOptions options,
        HttpClient httpClient,
        IReadOnlyDictionary<string, string> headers,
        TRequest input,
        CancellationToken cancellationToken,
        int? maximumRequestBytes = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        var protocol = options.TokenCounting
            ?? throw new InvalidOperationException("Input token counting is disabled for this endpoint.");
        cancellationToken.ThrowIfCancellationRequested();

        // Reuse routing and native tools without creating an inference usage report.
        var context = options.RequestContext?.Invoke();
        var active = options with { ActiveRequest = context };
        var body = RequestBodyOverlay.Apply(codec.WriteRequest(active, input, stream: false),
            options.RequestBody, context?.NativeTools);
        var payload = protocol.WriteBody(body, options.Model);
        if (payload.Length > maximumRequestBytes)
        {
            throw codec.CreateException("The token count request is too large.", statusCode: 413);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(options.BaseUri, protocol.Path(options.Model)))
        {
            Content = new ByteArrayContent(payload)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Headers.UserAgent.ParseAdd(CompatibleWire.UserAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        codec.AddHeaders(request, options.ApiKey);
        codec.AddRequestHeaders(request, active);
        RequestHeaders.Apply(request, headers);

        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                throw codec.CreateException(
                    $"{options.VendorName} token count failed (HTTP {status}).",
                    status, retryAfter: CompatibleRetryAfter.Read(response.Headers));
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(protocol.CountField, out var value)
                || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var count) || count < 0)
            {
                throw codec.CreateException($"{options.VendorName} returned an invalid input token count.");
            }

            return count;
        }
        catch (JsonException)
        {
            throw codec.CreateException($"{options.VendorName} token count response was not valid JSON.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw codec.CreateException($"{options.VendorName} token count timed out.", errorCode: "timeout");
        }
        catch (HttpRequestException exception)
        {
            throw codec.CreateException($"{options.VendorName} token count transport failed.", (int?)exception.StatusCode);
        }
    }
}
