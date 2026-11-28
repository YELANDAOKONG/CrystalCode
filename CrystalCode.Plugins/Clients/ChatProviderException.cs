namespace CrystalCode.Plugins.Clients;

/// <summary>
/// Base type for model client failures that carry HTTP facts.
/// Session retry reads status, error code, and Retry-After from this type.
/// </summary>
public abstract class ChatProviderException : Exception
{
    protected ChatProviderException(
        string message,
        int? statusCode,
        Exception? innerException,
        string? errorCode,
        TimeSpan? retryAfter,
        string? providerMessage = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        RetryAfter = retryAfter;
        ProviderMessage = providerMessage;
    }

    /// <summary>
    /// Gets the HTTP status code when the failure came from an HTTP response.
    /// </summary>
    public int? StatusCode { get; }

    /// <summary>
    /// Gets the provider error code when the response JSON included one.
    /// </summary>
    public string? ErrorCode { get; }

    /// <summary>
    /// Gets the wait requested by Retry-After or retry-after-ms, when present.
    /// </summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>Gets the provider's parsed message from its HTTP error response, when present.</summary>
    public string? ProviderMessage { get; }
}
