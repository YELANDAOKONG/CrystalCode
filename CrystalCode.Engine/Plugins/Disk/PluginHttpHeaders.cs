using System.Collections.Immutable;
using System.Net.Http.Headers;

namespace CrystalCode.Engine.Plugins.Disk;

internal static class PluginHttpHeaders
{
    public static ImmutableDictionary<string, ImmutableArray<string>> Snapshot(HttpHeaders? headers) =>
        headers is null
            ? ImmutableDictionary.Create<string, ImmutableArray<string>>(StringComparer.OrdinalIgnoreCase)
            : headers.NonValidated.ToImmutableDictionary(
                header => header.Key, header => header.Value.ToImmutableArray(), StringComparer.OrdinalIgnoreCase);

    public static void Copy(HttpHeaders destination, ImmutableDictionary<string, ImmutableArray<string>> headers)
    {
        foreach (var header in headers)
        {
            if (header.Value.Any(value => value is null || value.Any(character =>
                    (character < ' ' && character != '\t') || character == '\u007f'))
                || !destination.TryAddWithoutValidation(header.Key, header.Value))
            {
                throw new InvalidOperationException("The raw hook returned an invalid HTTP header.");
            }
        }
    }
}
