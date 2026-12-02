namespace CrystalCode.Providers.Protocol;

/// <summary>
/// Checks a media MIME type against the list a provider documents, so an
/// unsupported type fails here with its name instead of as a server error.
/// </summary>
internal static class MediaTypes
{
    public static readonly string[] OpenAIImages = ["image/png", "image/jpeg", "image/webp", "image/gif"];

    /// <summary>
    /// Returns the type without parameters, in lower case, or throws when the
    /// provider does not list it.
    /// </summary>
    public static string Require(string vendorName, string kind, string mimeType, IReadOnlyCollection<string> supported)
    {
        var bare = mimeType.Split(';')[0].Trim().ToLowerInvariant();
        if (!supported.Contains(bare, StringComparer.Ordinal))
        {
            throw new NotSupportedException($"{vendorName} does not accept {kind} type '{mimeType}'.");
        }

        return bare;
    }
}
