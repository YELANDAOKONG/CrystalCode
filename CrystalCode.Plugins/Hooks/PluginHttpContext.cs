using Crystal.Reasoning;

namespace CrystalCode.Plugins.Hooks;

/// <summary>Host and adapter facts shared by the HTTP hooks for one inference call.</summary>
public sealed record PluginHttpContext(
    string Provider,
    string Model,
    string Protocol,
    PluginHttpPurpose Purpose,
    string SessionId,
    string? ParentSessionId)
{
    public PluginModelPurpose? ModelPurpose { get; init; }
    public Guid InferenceId { get; init; }
    public string? Mode { get; init; }
    public string? ResourceKind { get; init; }
    public string? SessionThinking { get; init; }
    public string? ServiceTier { get; init; }
    public string? Speed { get; init; }
    public int? ContextWindow { get; init; }
    public int? MaxOutputTokens { get; init; }
    public ReasoningOptions? Reasoning { get; init; }
    public bool? IsStreaming { get; init; }
    public bool? IsMultimodal { get; init; }
}
