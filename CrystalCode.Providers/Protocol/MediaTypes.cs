namespace CrystalCode.Providers.Protocol;

/// <summary>
/// Checks a media MIME type against the list a provider documents, so an
/// unsupported type fails here with its name instead of as a server error.
/// </summary>
internal static class MediaTypes
{
    public static readonly string[] OpenAIImages = ["image/png", "image/jpeg", "image/webp", "image/gif"];

    public static readonly string[] AnthropicImages = ["image/jpeg", "image/png", "image/gif", "image/webp"];

    public static readonly string[] AnthropicDocuments = ["application/pdf", "text/plain"];

    /// <summary>
    /// Returns the type without parameters, in lower case, or throws when the
    /// provider does not list it.
    /// </summary>
    public static string Require(string vendorName, string kind, string mimeType, IReadOnlyCollection<string> supported)
    {
        var bare = Bare(mimeType);
        if (!supported.Contains(bare, StringComparer.Ordinal))
        {
            throw new NotSupportedException($"{vendorName} does not accept {kind} type '{mimeType}'.");
        }

        return bare;
    }

    /// <summary>
    /// Like <see cref="Require"/>, but only for the vendor's own endpoint. A
    /// gateway in front of other models may accept types the vendor does not
    /// list, so its types pass through unchanged.
    /// </summary>
    public static string RequireOnOfficialEndpoint(
        bool official, string vendorName, string kind, string mimeType, IReadOnlyCollection<string> supported) =>
        official ? Require(vendorName, kind, mimeType, supported) : mimeType;

    public static bool IsOpenAIEndpoint(Uri baseUri) =>
        baseUri.Host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase);

    private static string Bare(string mimeType) => mimeType.Split(';')[0].Trim().ToLowerInvariant();
}
