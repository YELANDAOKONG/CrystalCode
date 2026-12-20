namespace CrystalCode.Engine.Configuration;

/// <summary>
/// Per-model switches for the responses protocol, for endpoints whose request
/// shape differs from the public API. A null value keeps the default for the
/// provider's type.
/// </summary>
/// <param name="SystemAsInstructions">
/// Send system text in <c>instructions</c> instead of as system message items.
/// </param>
/// <param name="IncludeEncryptedReasoning">
/// Ask for encrypted reasoning content so reasoning can be replayed.
/// </param>
/// <param name="OmitMaxOutputTokens">
/// Leave out the output token cap.
/// </param>
/// <param name="SystemAsDeveloper">
/// Send system messages as developer messages in input, overriding <c>SystemAsInstructions</c>.
/// </param>
/// <param name="SessionAffinity">Send conversation routing headers on the official ChatGPT endpoint.</param>
/// <param name="PromptCacheKey">Send a conversation-derived cache key for official OpenAI API keys and ChatGPT.</param>
/// <param name="TurnAffinity">Reuse the ChatGPT route within a single turn.</param>
/// <param name="ClientRequestId">Generate a unique request ID for each attempt.</param>
public sealed record ResponsesRequestSettings(
    bool? SystemAsInstructions = null,
    bool? IncludeEncryptedReasoning = null,
    bool? OmitMaxOutputTokens = null,
    bool? SystemAsDeveloper = null,
    bool? SessionAffinity = null,
    bool? PromptCacheKey = null,
    bool? TurnAffinity = null,
    bool? ClientRequestId = null);
