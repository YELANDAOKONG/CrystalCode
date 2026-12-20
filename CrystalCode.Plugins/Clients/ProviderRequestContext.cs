namespace CrystalCode.Plugins.Clients;

/// <summary>Host identity and diagnostic sink captured for one provider request.</summary>
public sealed record ProviderRequestContext(
    string SessionId,
    string? ParentSessionId,
    Action<ProviderRequestUsage> ReportUsage,
    bool IsAuxiliary = false)
{
    /// <summary>Opaque identity shared only by inference requests in one turn.</summary>
    public object? TurnIdentity { get; init; }

    /// <summary>Native tool declarations authorized for this request, if any.</summary>
    public System.Text.Json.JsonElement? NativeTools { get; init; }

    public Action<bool>? ReportAttachmentUpload { get; init; }
}
