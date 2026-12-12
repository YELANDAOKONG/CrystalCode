using System.Collections.Immutable;

namespace CrystalCode.Plugins.Hooks;

/// <summary>A snapshot of an outbound HTTP request. A null body means no content.</summary>
public sealed record PluginHttpRequest(
    HttpMethod Method,
    Uri Uri,
    ImmutableDictionary<string, ImmutableArray<string>> Headers,
    ImmutableDictionary<string, ImmutableArray<string>> ContentHeaders,
    ImmutableArray<byte>? Body)
{
    // Headers, URIs, and bodies may carry secrets.
    public override string ToString() => nameof(PluginHttpRequest);
}
