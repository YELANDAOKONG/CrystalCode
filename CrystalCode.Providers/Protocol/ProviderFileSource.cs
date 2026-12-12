using System.Runtime.CompilerServices;

using Crystal.Media;

namespace CrystalCode.Providers.Protocol;

/// <summary>Associates a request-owned file ID with a media source by object identity.</summary>
internal static class ProviderFileSource
{
    private static readonly Uri Placeholder = new("urn:crystal:provider-file");
    private static readonly ConditionalWeakTable<MediaSource, string> FileIds = new();

    public static MediaSource Create(string fileId, long? length)
    {
        var source = new UriMediaSource(Placeholder, length);
        FileIds.Add(source, fileId);
        return source;
    }

    public static bool TryGetId(MediaSource source, out string? id) => FileIds.TryGetValue(source, out id);
}
