using CrystalCode.Engine.Plugins.Disk;

namespace CrystalCode.Engine.Authentication;

/// <summary>
/// What a client factory needs to reach one provider: an API key, or for an
/// authentication provider an integration handler and no key.
/// </summary>
public sealed record ProviderCredential
{
    public ProviderCredential(string apiKey, DelegatingHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(apiKey);
        ApiKey = apiKey;
        Handler = handler;
    }

    public string ApiKey { get; }

    /// <summary>
    /// Gets the integration handler, or null for an API key provider.
    /// </summary>
    public DelegatingHandler? Handler { get; }

    internal PluginHttpHooks? InferenceHooks { get; init; }

    /// <summary>
    /// Builds an HTTP client around the handler. The client owns the handler.
    /// </summary>
    public HttpClient CreateHttpClient(TimeSpan timeout)
    {
        if (Handler is null)
        {
            throw new InvalidOperationException("This credential has no handler.");
        }

        Handler.InnerHandler ??= new SocketsHttpHandler();
        return new HttpClient(Handler, disposeHandler: true) { Timeout = timeout };
    }

    /// <summary>Builds a caller-owned client with authentication and the inference HTTP raw hooks.</summary>
    public HttpClient CreateInferenceHttpClient(TimeSpan timeout, HttpMessageHandler? transport = null)
    {
        var last = Handler;
        while (last?.InnerHandler is DelegatingHandler next)
        {
            last = next;
        }

        var terminal = last?.InnerHandler ?? transport ?? new SocketsHttpHandler();
        var sender = InferenceHooks?.WrapRequest(terminal) ?? terminal;
        if (last is not null && !ReferenceEquals(last.InnerHandler, sender))
        {
            last.InnerHandler = sender;
        }

        var authenticated = Handler ?? sender;
        var receiver = InferenceHooks?.WrapResponse(authenticated) ?? authenticated;
        return new HttpClient(receiver, disposeHandler: true) { Timeout = timeout };
    }

    // The key is a secret.
    public override string ToString() => nameof(ProviderCredential);
}
