namespace CrystalCode.Engine.Events;

/// <summary>Provider and host details for a failed model turn.</summary>
public sealed record TurnFailureDetails(
    string Summary,
    int? HttpStatusCode,
    string? ErrorCode,
    string Message,
    string? ProviderMessage = null)
{
    public string ToDisplayText()
    {
        var lines = new List<string> { Summary };
        if (HttpStatusCode is int statusCode)
        {
            lines.Add($"HTTP status: {statusCode}");
        }

        if (!string.IsNullOrWhiteSpace(ErrorCode))
        {
            lines.Add($"Provider code: {ErrorCode}");
        }

        var detail = string.IsNullOrWhiteSpace(ProviderMessage) ? Message : ProviderMessage;
        if (!string.IsNullOrWhiteSpace(detail) && !string.Equals(detail, Summary, StringComparison.Ordinal))
        {
            lines.Add($"Provider message: {detail}");
        }

        return string.Join('\n', lines);
    }
}
