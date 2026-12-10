namespace CrystalCode.Engine.Tools.Web;

/// <summary>
/// A page fetch failure with a model-visible English message.
/// </summary>
public sealed class WebToolException(string message) : Exception(message);
