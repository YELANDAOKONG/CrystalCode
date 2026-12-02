namespace CrystalCode.Plugins.Formatting;

/// <summary>One file a formatter is asked to format.</summary>
public sealed record PluginFormatRequest
{
    public PluginFormatRequest(string path, bool inWorkspace, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(text);
        Path = path;
        InWorkspace = inWorkspace;
        Text = text;
    }

    /// <summary>
    /// Workspace-relative with forward slashes when <see cref="InWorkspace"/>
    /// is true, otherwise absolute.
    /// </summary>
    public string Path { get; }

    /// <summary>False for a file in a session-authorized directory outside the workspace.</summary>
    public bool InWorkspace { get; }

    /// <summary>The file text without its byte order mark.</summary>
    public string Text { get; }

    public override string ToString() => nameof(PluginFormatRequest);
}
