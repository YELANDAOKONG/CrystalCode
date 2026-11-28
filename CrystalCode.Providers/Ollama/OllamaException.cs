using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Ollama;

public sealed class OllamaException : ChatProviderException
{
    public OllamaException(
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
