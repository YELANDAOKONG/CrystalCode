using CrystalCode.Plugins.Clients;

namespace CrystalCode.Connections.Files;

internal sealed class FilesApiException(string message, int? statusCode = null, TimeSpan? retryAfter = null,
    string? errorCode = null, Exception? innerException = null)
    : ChatProviderException(message, statusCode, innerException, errorCode, retryAfter);
