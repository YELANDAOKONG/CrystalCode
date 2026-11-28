using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace CrystalCode.Providers.Compatible;

/// <summary>
/// Reads Chat Completions event data. A JSON document instead of an event
/// stream is reported as a provider fault rather than silently ending the
/// stream.
/// </summary>
internal static class CompatibleSse
{
    public static async IAsyncEnumerable<string> ReadDataAsync(
        StreamReader reader,
        CompatibleFaults faults,
        string vendorName,
        Action<JsonElement> observe,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(faults);
        ArgumentException.ThrowIfNullOrWhiteSpace(vendorName);

        var eventData = new StringBuilder();
        var hasData = false;
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            // A JSON body can be mislabelled as an event stream by a gateway,
            // and a compact JSON error has no SSE framing. Inspect the line
            // rather than the Content-Type header.
            if (line.TrimStart().StartsWith('{'))
            {
                var payload = new StringBuilder(line);
                payload.Append('\n');
                payload.Append(
                    await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
                throw faults.InvalidStreamBody(vendorName, payload.ToString(), observe);
            }

            if (line.Length == 0)
            {
                if (hasData)
                {
                    var eventPayload = eventData.ToString(0, eventData.Length - 1);
                    eventData.Clear();
                    hasData = false;
                    if (eventPayload == "[DONE]")
                    {
                        yield break;
                    }

                    if (eventPayload.Length > 0)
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

            var data = line[5..];
            if (data.StartsWith(' '))
            {
                data = data[1..];
            }

            eventData.Append(data);
            eventData.Append('\n');
            hasData = true;
        }

        if (hasData)
        {
            var data = eventData.ToString(0, eventData.Length - 1);
            if (data.Length > 0 && data != "[DONE]")
            {
                yield return data;
            }
        }
    }
}
