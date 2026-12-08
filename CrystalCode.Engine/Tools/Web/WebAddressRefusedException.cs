namespace CrystalCode.Engine.Tools.Web;

/// <summary>
/// Raised while connecting, when every address a host name resolves to is not
/// public. The HTTP stack wraps it in an <see cref="HttpRequestException"/>,
/// which keeps it as the inner exception; <c>webfetch</c> looks for it there
/// because the wrapper's own message gains the host and port.
/// </summary>
public sealed class WebAddressRefusedException : IOException
{
    public WebAddressRefusedException()
        : base(WebAddressPolicy.RefusalText)
    {
    }
}
