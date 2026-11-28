using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

using CrystalCode.Providers.Compatible;

namespace CrystalCode.Providers.Protocol;

/// <summary>
/// Reads protocol event data. A JSON document instead of an event stream, or
/// pretty-printed JSON instead of JSON lines, is a provider fault rather than
/// a stream that ended early.
/// </summary>
internal static class ProtocolStream
{
    public static async Task<T> ReadCompletionAsync<T>(
        HttpContent content,
        string vendorName,
        Func<JsonElement, T?> readCompletion,
        Func<string, string?, Exception?, Exception> create,
        Action<JsonElement> observe,
        CancellationToken cancellationToken) where T : class
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        await foreach (var data in ReadDataAsync(reader, jsonLines: false, vendorName, create, observe, cancellationToken)
            .ConfigureAwait(false))
        {
            try
            {
                using var document = JsonDocument.Parse(data);
                observe(document.RootElement);
                if (readCompletion(document.RootElement) is { } result)
                {
                    return result;
                }
            }
            catch (JsonException exception)
            {
                throw create($"{vendorName} stream contained invalid JSON.", null, exception);
            }
        }

        throw create($"{vendorName} stream ended before the candidate completed.", null, null);
    }

    public static async IAsyncEnumerable<string> ReadDataAsync(
        StreamReader reader,
        bool jsonLines,
        string vendorName,
        Func<string, string?, Exception?, Exception> create,
        Action<JsonElement> observe,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(create);
        ArgumentException.ThrowIfNullOrWhiteSpace(vendorName);

        var eventData = new StringBuilder();
        var hasEventData = false;
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            // A JSON body can be mislabelled as an event stream by a gateway,
            // and a compact JSON error has no SSE framing. Inspect the line
            // rather than the Content-Type header.
            if (!jsonLines && line.TrimStart().StartsWith('{'))
            {
                var body = await ReadRemainderAsync(reader, line, cancellationToken)
                    .ConfigureAwait(false);
                throw ProtocolFaults.FromBody(body, vendorName, "stream", create, observe);
            }

            if (!jsonLines)
            {
                if (line.Length == 0)
                {
                    if (hasEventData)
                    {
                        var eventPayload = eventData.ToString(0, eventData.Length - 1);
                        eventData.Clear();
                        hasEventData = false;
                        if (eventPayload.Length > 0 && eventPayload != "[DONE]")
                        {
                            yield return eventPayload;
                        }
                    }

                    continue;
                }

                if (!line.StartsWith("data:", StringComparison.Ordinal))
                {
                    continue;
                }

                var dataLine = line[5..];
                if (dataLine.StartsWith(' '))
                {
                    dataLine = dataLine[1..];
                }

                eventData.Append(dataLine);
                eventData.Append('\n');
                hasEventData = true;
                continue;
            }

            var data = line;
            if (data.Length == 0 || data == "[DONE]")
            {
                continue;
            }

            if (jsonLines && !IsJsonLine(data))
            {
                var body = await ReadRemainderAsync(reader, data, cancellationToken)
                    .ConfigureAwait(false);
                throw JsonLineBody(body, vendorName, create, observe);
            }

            yield return data;
        }

        if (!jsonLines && hasEventData)
        {
            var data = eventData.ToString(0, eventData.Length - 1);
            if (data.Length > 0 && data != "[DONE]")
            {
                yield return data;
            }
        }
    }

    private static bool IsJsonLine(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length > 1 && trimmed[0] == '{' && trimmed[^1] == '}';
    }

    private static Exception JsonLineBody(
        string body,
        string vendorName,
        Func<string, string?, Exception?, Exception> create,
        Action<JsonElement> observe)
    {
        if (CompatibleWire.TryReadError(body, out var code, out var providerMessage, observe))
        {
            return create(
                ProtocolFaults.Describe(vendorName, "stream", code, providerMessage),
                code,
                null);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
        }
        catch (JsonException exception)
        {
            return create($"{vendorName} stream contained invalid JSON.", null, exception);
        }

        return create($"{vendorName} stream did not contain JSON lines.", null, null);
    }

    private static async Task<string> ReadRemainderAsync(
        StreamReader reader,
        string firstLine,
        CancellationToken cancellationToken)
    {
        var payload = new StringBuilder(firstLine);
        payload.Append('\n');
        payload.Append(await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
        return payload.ToString();
    }
}
