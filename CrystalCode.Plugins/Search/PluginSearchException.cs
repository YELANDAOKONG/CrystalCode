namespace CrystalCode.Plugins.Search;

/// <summary>
/// A search failure with a model-visible English message that carries no secret.
/// </summary>
public sealed class PluginSearchException : Exception
{
    public PluginSearchException(string message, bool canFallBack = false)
        : base(message)
    {
        CanFallBack = canFallBack;
    }

    /// <summary>
    /// Gets whether another provider may be tried. True when the provider is
    /// unreachable, rate limited, or failing on its side; false for a rejected
    /// request, which another provider would not fix.
    /// </summary>
    public bool CanFallBack { get; }
}
