using System.Text.Json;

namespace CrystalCode.Engine.Configuration;

/// <summary>
/// Per-model limits, capabilities, and provider options. Context size is
/// required. The current thinking gear is a host setting, not a model field.
/// Audio, video, and file input are stored declarations.
/// </summary>
public sealed record ModelSettings
{
    public ModelSettings(
        int contextWindow,
        IReadOnlyList<int>? contextWindows = null,
        int? maxTokens = null,
        bool thinking = false,
        IReadOnlyList<string>? thinkingEfforts = null,
        bool thinkingCanDisable = true,
        bool imageInput = false,
        bool audioInput = false,
        bool videoInput = false,
        bool fileInput = false,
        bool textTools = false,
        IReadOnlyList<string>? serviceTiers = null,
        IReadOnlyList<string>? speeds = null,
        JsonElement? options = null,
        ResponsesRequestSettings? responses = null,
        JsonElement? body = null,
        System.Text.Json.JsonElement? nativeTools = null)
    {
        if (contextWindow <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(contextWindow),
                contextWindow,
                "Context window must be positive.");
        }

        if (options is { ValueKind: not JsonValueKind.Object })
        {
            throw new ArgumentException("Model options must be a JSON object.", nameof(options));
        }

        if (body is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null) })
        {
            throw new ArgumentException("Model body must be a JSON object.", nameof(body));
        }

        if (maxTokens is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxTokens),
                maxTokens,
                "Maximum token count must be positive.");
        }

        ContextWindow = contextWindow;
        var windows = contextWindows is { Count: > 0 } ? contextWindows.ToArray() : [contextWindow];
        if (windows.Any(window => window <= 0 || window > contextWindow)
            || windows.Distinct().Count() != windows.Length)
        {
            throw new ArgumentException(
                "Context windows must be distinct positive token counts within contextWindow.",
                nameof(contextWindows));
        }

        Array.Sort(windows);
        ContextWindows = Array.AsReadOnly(windows);
        Options = options?.Clone();
        NativeTools = NativeToolSettings.Read(nativeTools);
        Body = body is { ValueKind: JsonValueKind.Object } ? body.Value.Clone() : null;
        MaxTokens = maxTokens;
        Thinking = thinking;
        ThinkingEfforts = NormalizeEfforts(thinking, thinkingEfforts);
        ImageInput = imageInput;
        ThinkingCanDisable = thinkingCanDisable;
        AudioInput = audioInput;
        VideoInput = videoInput;
        FileInput = fileInput;
        ServiceTiers = CatalogSlots.Normalize(serviceTiers, "Service tier");
        Speeds = CatalogSlots.Normalize(speeds, "Speed");
        TextTools = textTools;
        Responses = responses;
    }

    /// <summary>
    /// Gets the responses-protocol request switches the operator declared, or
    /// null when none were.
    /// </summary>
    public ResponsesRequestSettings? Responses { get; }

    public int ContextWindow { get; }

    public IReadOnlyList<int> ContextWindows { get; }

    /// <summary>Gets the JSON options interpreted by the selected provider adapter.</summary>
    public JsonElement? Options { get; }

    /// <summary>
    /// Gets the JSON object merged into every request body for this model after
    /// the endpoint's body. A null value removes a field the adapter writes.
    /// </summary>
    public JsonElement? Body { get; }

    /// <summary>Provider-native declarations. An empty array explicitly disables inheritance.</summary>
    public System.Text.Json.JsonElement? NativeTools { get; }

    public int? MaxTokens { get; }

    public bool Thinking { get; }

    public IReadOnlyList<string> ThinkingEfforts { get; }

    /// <summary>
    /// Gets whether the operator declared that the model writes free-form text
    /// for tools that take one block of text. Only the responses protocol can
    /// carry it. The host still runs those tools as JSON tools.
    /// </summary>
    public bool TextTools { get; }

    /// <summary>Gets whether the configured model accepts image input.</summary>
    public bool ImageInput { get; }

    /// <summary>
    /// Gets whether the host may ask this model to disable thinking.
    /// Gemini 3 models reject that request.
    /// </summary>
    public bool ThinkingCanDisable { get; }

    /// <summary>
    /// Gets whether the operator declared audio input. The host sends audio only to
    /// the audio description model; a session model never receives it.
    /// </summary>
    public bool AudioInput { get; }

    /// <summary>
    /// Gets whether the operator declared video input. The host sends video only to
    /// the video description model; a session model never receives it.
    /// </summary>
    public bool VideoInput { get; }

    /// <summary>Gets whether the operator declared file input.</summary>
    public bool FileInput { get; }

    /// <summary>
    /// Service-tier tokens this model accepts. Empty means the slot is unsupported.
    /// </summary>
    public IReadOnlyList<string> ServiceTiers { get; }

    /// <summary>
    /// Speed tokens this model accepts. Empty means the slot is unsupported.
    /// </summary>
    public IReadOnlyList<string> Speeds { get; }

    public bool AllowsEffort(string effort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(effort);
        if (!Thinking || ThinkingEfforts.Count == 0)
        {
            return false;
        }

        if (!ThinkingSelection.TryNormalizeEffort(effort, out var normalized))
        {
            return false;
        }

        foreach (var allowed in ThinkingEfforts)
        {
            if (string.Equals(allowed, normalized, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public override string ToString() => nameof(ModelSettings);

    private static IReadOnlyList<string> NormalizeEfforts(
        bool thinking,
        IReadOnlyList<string>? thinkingEfforts)
    {
        if (thinkingEfforts is null || thinkingEfforts.Count == 0)
        {
            return [];
        }

        if (!thinking)
        {
            throw new ArgumentException(
                "Thinking efforts require thinking to be enabled.",
                nameof(thinkingEfforts));
        }

        var normalized = new List<string>(thinkingEfforts.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var effort in thinkingEfforts)
        {
            if (string.IsNullOrWhiteSpace(effort))
            {
                throw new ArgumentException(
                    "Thinking effort must be an effort token that starts with a letter "
                    + "and then uses only letters, digits, underscores, and hyphens.",
                    nameof(thinkingEfforts));
            }

            // none/off/default are host sentinels, not Crystal effort names.
            if (ThinkingSelection.IsDisabledAlias(effort)
                || new ThinkingSelection(effort) == ThinkingSelection.Default)
            {
                continue;
            }

            if (!ThinkingSelection.TryNormalizeEffort(effort, out var name))
            {
                throw new ArgumentException(
                    "Thinking effort must be an effort token that starts with a letter "
                    + "and then uses only letters, digits, underscores, and hyphens. "
                    + "Use none or off to disable thinking.",
                    nameof(thinkingEfforts));
            }

            if (!seen.Add(name))
            {
                throw new ArgumentException(
                    $"Thinking effort '{name}' is listed more than once.",
                    nameof(thinkingEfforts));
            }

            normalized.Add(name);
        }

        return normalized;
    }
}
