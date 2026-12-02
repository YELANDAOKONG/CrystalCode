namespace CrystalCode.Plugins.Formatting.Interfaces;

/// <summary>
/// Formats file text inside the plugin process. The host runs it only for a
/// <c>formatter.entries</c> item in <c>config.json</c> that names it, so
/// registering a formatter does not turn it on.
/// </summary>
public interface IPluginFormatter
{
    /// <summary>
    /// The name an entry writes as <c>plugin</c>. It is 1 to 64 ASCII letters,
    /// digits, hyphens, underscores, or dots, and is compared without case.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// File extensions this formatter handles, each starting with a dot,
    /// compared without case.
    /// </summary>
    IReadOnlyList<string> Extensions { get; }

    /// <summary>
    /// Returns the formatted text, or null to leave the file as it is. The
    /// host owns the file: it decodes and encodes UTF-8, keeps the byte order
    /// mark, applies the configured line ending policy, and writes the result
    /// only if the file still holds the bytes the request was read from.
    /// </summary>
    Task<string?> FormatAsync(PluginFormatRequest request, CancellationToken cancellationToken);
}
