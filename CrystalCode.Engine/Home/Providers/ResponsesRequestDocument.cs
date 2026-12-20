namespace CrystalCode.Engine.Home.Providers;

internal sealed class ResponsesRequestDocument
{
    public bool? SystemAsInstructions { get; set; }

    public bool? IncludeEncryptedReasoning { get; set; }

    public bool? OmitMaxOutputTokens { get; set; }

    /// <summary>Removed switch. Present only so a file that still sets it fails loading.</summary>
    public bool? OmitSampling { get; set; }

    public bool? SystemAsDeveloper { get; set; }

    public bool? SessionAffinity { get; set; }

    public bool? TurnAffinity { get; set; }

    public bool? ClientRequestId { get; set; }

    public bool? PromptCacheKey { get; set; }
}
