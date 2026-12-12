using System.Collections.Immutable;
using System.Net;

namespace CrystalCode.Plugins.Hooks;

/// <summary>A snapshot of an inference HTTP response's status and headers.</summary>
public sealed record PluginHttpResponse(
    HttpStatusCode StatusCode,
    ImmutableDictionary<string, ImmutableArray<string>> Headers,
    ImmutableDictionary<string, ImmutableArray<string>> ContentHeaders)
{
    /// <summary>
    /// Optionally opens a readable replacement stream when the body is consumed.
    /// The input is the output of any previous body transform. The host owns both
    /// streams, and disposes them even if the returned stream leaves its input open.
    /// </summary>
    public Func<Stream, CancellationToken, ValueTask<Stream>>? TransformBodyAsync { get; init; }

    public override string ToString() => nameof(PluginHttpResponse);
}
