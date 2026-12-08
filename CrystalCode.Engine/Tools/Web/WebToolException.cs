namespace CrystalCode.Engine.Tools.Web;

/// <summary>
/// A web tool failure with a model-visible English message.
/// </summary>
public sealed class WebToolException : Exception
{
    public WebToolException(string message, bool canFallBack = false)
        : base(message)
    {
        CanFallBack = canFallBack;
    }

    /// <summary>
    /// Gets whether another search provider may be tried. True for a provider
    /// that is unreachable, rate limited, or failing on its side; false for a
    /// rejected request, which another provider would not fix.
    /// </summary>
    public bool CanFallBack { get; }
}
