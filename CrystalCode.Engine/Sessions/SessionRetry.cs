using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Files;
using CrystalCode.Plugins.Clients;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Classifies model-round failures and computes backoff, matching OpenCode session retry.
/// </summary>
public static class SessionRetry
{
    public static readonly TimeSpan MaximumDelay = TimeSpan.FromMilliseconds(int.MaxValue);
    private const int FailureMessageLimit = 2000;
    private static readonly Regex CredentialValue = new(
        @"(?i)([""']?\b(?:api[_-]?key|authorization|token|password|secret)\b[""']?\s*[:=]\s*[""']?)(?:Bearer\s+)?[^\s,;""'}]+|\bBearer\s+[A-Za-z0-9._~+/=-]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// A peer that has already closed the socket fails again on the same
    /// upload. One retry replaces a stale pooled connection; further
    /// attempts spend the budget without a different result.
    /// </summary>
    private const int ClosedUploadRetries = 1;

    private static readonly HashSet<string> NonRetryableCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "insufficient_quota",
        "usage_not_included",
        "invalid_prompt",
        "context_length_exceeded"
    };

    private static readonly Regex[] RetryablePatterns =
    [
        new("429|500|502|503|504|524", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(
            "rate increased too quickly|rate limit|rate-limit|rate_limit|too many requests",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(
            "overloaded|service unavailable|service_unavailable|service-unavailable|internal error|internal_error|internal server error|server error|server_error|server-error|provider returned error|provider_returned_error|provider-returned-error",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(
            "terminated|fetch failed|failed to fetch|network[-_\\s]error|upstream connect|connection error|connection refused|connection lost|socket connection was closed|socket hang up|reset before headers|getaddrinfo|enotfound|eai_again|econnrefused|econnreset|etimedout",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(
            "^timeout$|\\b(?:request|response|connection|network|stream|read) (?:timeout|timed out|time out)\\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(
            "try your request again|retry your request|resource exhausted|resource_exhausted",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(
            "\\btry again (?:later|in\\b)|\\b(?:currently|temporarily) at capacity\\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled),
        new(
            "stream ended|ended before (?:every )?candidate",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled)
    ];

    public static TimeSpan Delay(
        SessionRetryOptions options,
        int attempt,
        TimeSpan? retryAfter,
        double jitter)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (attempt <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(attempt), attempt, "Attempt must be positive.");
        }

        if (!double.IsFinite(jitter) || jitter is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(jitter), jitter, "Jitter must be between 0 and 1.");
        }

        if (retryAfter is { } header)
        {
            return Cap(header, MaximumDelay);
        }

        var ceiling = Min(options.MaximumDelayWithoutHeaders, MaximumDelay);
        var baseMilliseconds = options.InitialDelay.TotalMilliseconds
            * Math.Pow(options.BackoffFactor, attempt - 1);
        var withJitter = baseMilliseconds + (baseMilliseconds * options.JitterFactor * jitter);
        if (!double.IsFinite(withJitter) || withJitter > ceiling.TotalMilliseconds)
        {
            return ceiling;
        }

        return TimeSpan.FromMilliseconds(Math.Ceiling(withJitter));
    }

    public static bool TryDescribe(Exception exception, out SessionRetryable retryable)
    {
        ArgumentNullException.ThrowIfNull(exception);
        retryable = null!;
        if (FindAttachmentFailure(exception) is not null)
        {
            return false;
        }

        var fault = FindFault(exception);
        var text = CombinedText(exception);
        if (IsOverflow(fault, text) || IsNonRetryableCode(fault) || IsNonRetryableStatus(fault))
        {
            return false;
        }

        if (IsRetryableStatus(fault)
            || MatchesRetryableMessage(text)
            || IsTransientTransport(exception))
        {
            retryable = new SessionRetryable(OperatorMessage(exception, text), fault?.RetryAfter);
            return true;
        }

        return false;
    }

    public static async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> action,
        SessionRetryOptions options,
        Action<SessionRetryAttempt>? onRetry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(options);

        var attempt = 0;
        while (true)
        {
            try
            {
                return await action(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                attempt++;
                if (attempt > AttemptLimit(options, exception)
                    || !TryDescribe(exception, out var retryable))
                {
                    throw;
                }

                var delay = Delay(options, attempt, retryable.RetryAfter, options.Jitter());
                onRetry?.Invoke(new SessionRetryAttempt(attempt, retryable.Message, delay));
                await options.WaitAsync(delay, cancellationToken);
            }
        }
    }

    internal static string DescribeFinalFault(Exception exception)
    {
        if (FindAttachmentFailure(exception) is { } attachmentFailure)
        {
            return attachmentFailure.Message;
        }

        var fault = FindFault(exception);
        if (IsOverflow(fault, CombinedText(exception)))
        {
            return "The model request exceeded the context window.";
        }

        return (fault?.StatusCode ?? (int?)(exception as HttpRequestException)?.StatusCode) switch
        {
            401 or 403 => "The model provider denied access. Check the configured credentials and model access.",
            404 => "The model provider could not find the requested model or endpoint.",
            408 or 504 => "The request timed out.",
            413 => "The model request is too large. Trim older attachments or reduce the input.",
            429 => "The model provider rate limit was reached.",
            >= 500 and < 600 => "The model provider returned a server error.",
            _ when exception is TimeoutException or OperationCanceledException => "The request timed out.",
            _ when exception is HttpRequestException { StatusCode: null } => "The model provider could not be reached.",
            _ => "The model request failed."
        };
    }

    internal static TurnFailureDetails DescribeFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var summary = DescribeFinalFault(exception);
        if (FindAttachmentFailure(exception) is not null)
        {
            return new TurnFailureDetails(summary, null, null, summary);
        }

        var providerFailure = exception as ChatProviderException;
        return new TurnFailureDetails(
            summary,
            providerFailure?.StatusCode,
            providerFailure?.ErrorCode is { } errorCode ? SafeFailureMessage(errorCode) : null,
            SafeFailureMessage(exception.Message),
            providerFailure?.ProviderMessage is { } providerMessage
                ? SafeFailureMessage(providerMessage)
                : null);
    }

    private static string SafeFailureMessage(string message)
    {
        var redacted = CredentialValue.Replace(message, "$1[redacted]");
        return redacted.Length <= FailureMessageLimit
            ? redacted
            : redacted[..FailureMessageLimit];
    }

    private static Exception? FindAttachmentFailure(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is FileAttachmentPreparationException or RemoteFileReferenceMissingException)
            {
                return current;
            }
        }

        return null;
    }

    private static ChatProviderException? FindFault(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is ChatProviderException fault)
            {
                return fault;
            }
        }

        return null;
    }

    private static bool IsOverflow(ChatProviderException? fault, string text)
    {
        if (fault?.ErrorCode is not null
            && fault.ErrorCode.Equals("context_length_exceeded", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return text.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase)
            || text.Contains("context window", StringComparison.OrdinalIgnoreCase)
            || text.Contains("maximum context", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNonRetryableCode(ChatProviderException? fault)
    {
        return fault?.ErrorCode is not null && NonRetryableCodes.Contains(fault.ErrorCode);
    }

    private static bool IsNonRetryableStatus(ChatProviderException? fault)
    {
        return fault?.StatusCode is 401 or 403 or 413;
    }

    private static bool IsRetryableStatus(ChatProviderException? fault)
    {
        if (fault?.StatusCode is not { } status)
        {
            return false;
        }

        return status is 404 or 408 or 429 || status >= 500;
    }

    private static bool MatchesRetryableMessage(string text)
    {
        foreach (var pattern in RetryablePatterns)
        {
            if (pattern.IsMatch(text))
            {
                return true;
            }
        }

        return false;
    }

    private static int AttemptLimit(SessionRetryOptions options, Exception exception)
    {
        if (!IsClosedUpload(exception))
        {
            return options.MaximumRetries;
        }

        return Math.Min(ClosedUploadRetries, options.MaximumRetries);
    }

    /// <summary>
    /// .NET reports a socket that closes while the request body is copied
    /// with these messages. <see cref="SocketError.Shutdown"/> is Unix
    /// EPIPE, including when the runtime text is localized.
    /// </summary>
    private static bool IsClosedUpload(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SocketException { SocketErrorCode: SocketError.Shutdown })
            {
                return true;
            }

            if (current.Message.Contains(
                    "Error while copying content to a stream",
                    StringComparison.Ordinal)
                || current.Message.Contains(
                    "Unable to write data to the transport connection",
                    StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTransientTransport(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is HttpRequestException or IOException or SocketException or TimeoutException)
            {
                return true;
            }

            if (current is TaskCanceledException)
            {
                return true;
            }
        }

        return false;
    }

    private static string CombinedText(Exception exception)
    {
        var builder = new StringBuilder();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(current.Message);
            if (current is ChatProviderException { ErrorCode: { Length: > 0 } code })
            {
                builder.Append('\n');
                builder.Append(code);
            }
        }

        return builder.ToString();
    }

    private static string OperatorMessage(Exception exception, string text)
    {
        if (text.Contains("too_many_requests", StringComparison.OrdinalIgnoreCase))
        {
            return "Too Many Requests";
        }

        if (text.Contains("overloaded", StringComparison.OrdinalIgnoreCase)
            || text.Contains("resource_exhausted", StringComparison.OrdinalIgnoreCase)
            || text.Contains("resource exhausted", StringComparison.OrdinalIgnoreCase)
            || text.Contains("unavailable", StringComparison.OrdinalIgnoreCase))
        {
            return "Provider is overloaded";
        }

        return exception.Message;
    }

    private static TimeSpan Cap(TimeSpan value, TimeSpan maximum) =>
        value > maximum ? maximum : value;

    private static TimeSpan Min(TimeSpan left, TimeSpan right) =>
        left < right ? left : right;
}
