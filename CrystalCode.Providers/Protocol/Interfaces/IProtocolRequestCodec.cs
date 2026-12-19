namespace CrystalCode.Providers.Protocol.Interfaces;

internal interface IProtocolRequestCodec<in TRequest>
{
    byte[] WriteRequest(ProtocolOptions options, TRequest request, bool stream);

    IReadOnlyList<string> ReservedHeaders => [];

    void AddHeaders(HttpRequestMessage request, string apiKey);

    void AddRequestHeaders(HttpRequestMessage request, ProtocolOptions options) { }

    Exception CreateException(
        string message,
        int? statusCode = null,
        Exception? innerException = null,
        string? errorCode = null,
        TimeSpan? retryAfter = null,
        string? providerMessage = null);
}
