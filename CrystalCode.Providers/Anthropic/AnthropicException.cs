using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Anthropic;

public sealed class AnthropicException : ChatProviderException
{
    public AnthropicException(
        string message,
        int? statusCode = null,
        Exception? innerException = null,
        string? errorCode = null,
        TimeSpan? retryAfter = null,
        string? providerMessage = null)
        : base(message, statusCode, innerException, errorCode, retryAfter, providerMessage)
    {
    }
}
