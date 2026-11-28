using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Responses;

public sealed class ResponsesException : ChatProviderException
{
    public ResponsesException(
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
