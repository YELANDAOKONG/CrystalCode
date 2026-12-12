using CrystalCode.Plugins.Clients;

namespace CrystalCode.Connections.Files;

internal sealed class FilesApiException(string message, int? statusCode = null, TimeSpan? retryAfter = null)
    : ChatProviderException(message, statusCode, null, null, retryAfter);
