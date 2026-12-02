using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;
using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Protocol;
using CrystalCode.Providers.Protocol.Interfaces;

namespace CrystalCode.Providers.Gemini;

internal sealed class GeminiCodec : IProtocolCodec
{
    private const string ApiKeyHeader = "x-goog-api-key";
    internal const string PartStateFormat = "gemini.part";
    private const int Gemini25LowThinkingBudget = 1024;
    private const int Gemini25MediumThinkingBudget = 8192;
    private const int Gemini25HighThinkingBudget = 24576;
    private readonly string _model;

    public GeminiCodec(string model) => _model = model;

    public string Path => $"models/{Uri.EscapeDataString(_model)}:generateContent";

    public string GetPath(bool stream) => stream
        ? $"models/{Uri.EscapeDataString(_model)}:streamGenerateContent?alt=sse"
        : Path;

    public IReadOnlyList<string> ReservedHeaders => [ApiKeyHeader];

    public void AddHeaders(HttpRequestMessage request, string apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Add(ApiKeyHeader, apiKey);
        }
    }

    public byte[] WriteRequest(ProtocolOptions options, ChatRequest request, bool stream)
    {
        ProcessingSlots.RejectSpeed(options.Speed, options.VendorName);
        JsonOutputGuard.Reject(request.JsonOutput, "Gemini");
        if (request.Items.Count == 0)
        {
            throw new ArgumentException("Gemini requires at least one transcript item.", nameof(request));
        }

        var contents = new JsonArray();
        var systemParts = new JsonArray();
        var callNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new Dictionary<string, string>(StringComparer.Ordinal);
        JsonObject? lastPart = null;
        foreach (var item in request.Items)
        {
            switch (item)
            {
                case ChatMessage message when message.Role == ChatRole.System:
                    systemParts.Add(new JsonObject { ["text"] = message.Text });
                    lastPart = null;
                    break;
                case ChatMessage message:
                    FlushPending(pending);
                    lastPart = new JsonObject { ["text"] = message.Text };
                    AddPart(contents, message.Role == ChatRole.Assistant ? "model" : "user", lastPart);
                    break;
                case ToolCall call:
                    ToolInputJson.RequireJsonCall(call, options.VendorName);
                    var arguments = JsonNode.Parse(ToolInputJson.ArgumentsOrEmptyObject(call)) as JsonObject
                        ?? throw new JsonException("Gemini tool arguments must be a JSON object.");
                    lastPart = new JsonObject
                    {
                        ["functionCall"] = new JsonObject
                        {
                            ["name"] = call.Name,
                            ["args"] = arguments
                        }
                    };
                    if (!IsSyntheticCallId(call.CallId))
                    {
                        lastPart["functionCall"]!["id"] = call.CallId;
                    }
                    AddPart(contents, "model", lastPart);
                    callNames[call.CallId] = call.Name;
                    pending[call.CallId] = call.Name;
                    break;
                case ToolResult result:
                    if (!callNames.TryGetValue(result.CallId, out var name))
                    {
                        throw new NotSupportedException(
                            "Gemini tool result has no matching tool call.");
                    }

                    lastPart = CreateResult(result.CallId, name, result.Text,
                        result.Status == ToolResultStatus.Failure);
                    AddPart(contents, "user", lastPart);
                    pending.Remove(result.CallId);
                    break;
                case ChatReasoningItem reasoning when ReasoningReplay.IsReplayable(reasoning.Content, PartStateFormat):
                    var raw = JsonNode.Parse(reasoning.Content.State!.Data.Span) as JsonObject
                        ?? throw new JsonException("Gemini part state is invalid.");
                    ApplyPartState(contents, ref lastPart, raw);
                    break;
                case ChatReasoningItem fallback:
                    // Another provider produced this block. Replay its readable
                    // text as a model text part so a model switch does not fail
                    // the turn; a block without readable text is omitted.
                    var readable = ReasoningReplay.ReadableText(fallback.Content);
                    if (readable.Length == 0)
                    {
                        break;
                    }

                    lastPart = new JsonObject { ["text"] = readable };
                    AddPart(contents, "model", lastPart);
                    break;
                default:
                    throw new NotSupportedException(
                        $"Gemini does not support chat item type {item.GetType().Name}.");
            }
        }

        FlushPending(pending);
        var root = new JsonObject { ["contents"] = contents };
        if (systemParts.Count > 0)
        {
            root["systemInstruction"] = new JsonObject { ["parts"] = systemParts };
        }

        if (request.Tools.Count > 0)
        {
            var declarations = new JsonArray();
            foreach (var tool in request.Tools)
            {
                declarations.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description ?? string.Empty,
                    ["parametersJsonSchema"] = JsonNode.Parse(
                        ToolInputJson.RequireSchema(tool, options.VendorName).GetRawText())
                });
            }

            root["tools"] = new JsonArray(new JsonObject
            {
                ["functionDeclarations"] = declarations
            });
        }

        if (options.ServiceTier is { } serviceTier)
        {
            root["serviceTier"] = serviceTier;
        }

        var generation = new JsonObject();
        if (options.MaxTokens is { } maxTokens)
        {
            generation["maxOutputTokens"] = maxTokens;
        }

        WriteReasoning(generation, request.Reasoning);
        if (generation.Count > 0)
        {
            root["generationConfig"] = generation;
        }

        return JsonSerializer.SerializeToUtf8Bytes(root);
    }

    public ChatResponse ReadResponse(JsonElement root)
    {
        if (ProtocolFaults.TryCreate(
            root,
            "Gemini",
            "response",
            (message, code, inner) => CreateException(message, innerException: inner, errorCode: code),
            out var fault))
        {
            throw fault;
        }

        if (!root.TryGetProperty("candidates", out var candidates)
            || candidates.ValueKind != JsonValueKind.Array
            || candidates.GetArrayLength() == 0)
        {
            // A blocked prompt returns no candidate, only the reason.
            if (IsPromptBlocked(root))
            {
                return new ChatResponse(
                    [new ChatCandidate([], FinishReason.ContentFilter)],
                    ReadUsage(root));
            }

            throw CreateException("Gemini response contained no candidates.");
        }

        var result = new List<ChatCandidate>();
        foreach (var candidate in candidates.EnumerateArray())
        {
            var hasTools = CandidateHasFunctionCall(candidate);
            var finish = ReadFinish(candidate, hasTools);
            var items = new List<ChatItem>();
            if (candidate.TryGetProperty("content", out var content)
                && content.TryGetProperty("parts", out var parts))
            {
                foreach (var part in parts.EnumerateArray())
                {
                    ReadPart(part, items, finish == FinishReason.ToolCalls);
                }
            }

            result.Add(new ChatCandidate(items, finish));
        }

        return new ChatResponse(result, ReadUsage(root));
    }

    public IProtocolStreamParser CreateStreamParser() => new GeminiStreamParser();

    public Exception CreateException(
        string message,
        int? statusCode = null,
        Exception? innerException = null,
        string? errorCode = null,
        TimeSpan? retryAfter = null,
        string? providerMessage = null) =>
        new GeminiException(message, statusCode, innerException, errorCode, retryAfter, providerMessage);

    internal static void AddPart(JsonArray contents, string role, JsonObject part)
    {
        if (contents.Count > 0
            && ((JsonObject)contents[^1]!)["role"]?.GetValue<string>() == role)
        {
            ((JsonArray)((JsonObject)contents[^1]!)["parts"]!).Add(part);
            return;
        }

        contents.Add(new JsonObject
        {
            ["role"] = role,
            ["parts"] = new JsonArray(part)
        });
    }

    internal static JsonObject CreateResult(string callId, string name, string text, bool failed)
    {
        var response = new JsonObject
        {
            ["functionResponse"] = new JsonObject
            {
                ["name"] = name,
                ["response"] = new JsonObject { [failed ? "error" : "result"] = text }
            }
        };
        if (!IsSyntheticCallId(callId))
        {
            response["functionResponse"]!["id"] = callId;
        }

        return response;
    }

    private static bool IsSyntheticCallId(string callId) =>
        callId.StartsWith("gemini_", StringComparison.Ordinal);

    private static void ApplyPartState(JsonArray contents, ref JsonObject? lastPart, JsonObject raw)
    {
        // A function-call signature only replaces a call this request already
        // wrote. Inserting it alone would replay a call that was not kept.
        if (raw["functionCall"] is not null)
        {
            if (lastPart is not null && SamePart(lastPart, raw))
            {
                ReplaceLastPart(contents, raw);
            }

            lastPart = null;
            return;
        }

        if (raw["thought"]?.GetValue<bool>() == true)
        {
            AddPart(contents, "model", raw);
        }
        else if (lastPart is not null && SamePart(lastPart, raw))
        {
            ReplaceLastPart(contents, raw);
        }
        else
        {
            AddPart(contents, "model", raw);
        }

        lastPart = null;
    }

    private static void ReplaceLastPart(JsonArray contents, JsonObject raw)
    {
        var parts = (JsonArray)((JsonObject)contents[^1]!)["parts"]!;
        parts[^1] = raw;
    }

    private static bool SamePart(JsonObject current, JsonObject replay)
    {
        if (current["functionCall"] is not null && replay["functionCall"] is not null)
        {
            return true;
        }

        return current["text"] is JsonValue currentText
            && replay["text"] is JsonValue replayText
            && currentText.GetValue<string>() == replayText.GetValue<string>();
    }

    internal static void ReadPart(JsonElement part, List<ChatItem> items, bool includeTools = true)
    {
        if (part.TryGetProperty("functionCall", out var function))
        {
            if (!includeTools)
            {
                return;
            }

            var name = function.GetProperty("name").GetString() ?? string.Empty;
            var id = function.TryGetProperty("id", out var identifier)
                ? identifier.GetString()
                : null;
            id ??= $"gemini_{Guid.NewGuid():N}";
            var callState = part.TryGetProperty("thoughtSignature", out _)
                ? new OpaqueReasoningState(
                    PartStateFormat,
                    Encoding.UTF8.GetBytes(part.GetRawText()))
                : null;
            var args = function.TryGetProperty("args", out var arguments)
                ? arguments.GetRawText()
                : "{}";
            items.Add(new ToolCall(id, name, args, ToolInputKind.Json));
            if (callState is not null)
            {
                items.Add(new ChatReasoningItem(new ReasoningContent([], callState)));
            }

            return;
        }

        if (!part.TryGetProperty("text", out var text))
        {
            return;
        }

        var value = text.GetString() ?? string.Empty;
        if (part.TryGetProperty("thought", out var thought) && thought.GetBoolean())
        {
            var thoughtState = new OpaqueReasoningState(
                PartStateFormat,
                Encoding.UTF8.GetBytes(part.GetRawText()));
            items.Add(new ChatReasoningItem(new ReasoningContent(
                [new ReasoningText(value, ReasoningTextKind.Summary)],
                thoughtState)));
            return;
        }

        var state = part.TryGetProperty("thoughtSignature", out _)
            ? new OpaqueReasoningState(PartStateFormat, Encoding.UTF8.GetBytes(part.GetRawText()))
            : null;
        if (value.Length > 0)
        {
            items.Add(new ChatMessage(ChatRole.Assistant, value));
        }

        if (state is not null)
        {
            items.Add(new ChatReasoningItem(new ReasoningContent([], state)));
        }
    }

    internal static FinishReason ReadFinish(JsonElement candidate, bool hasTools)
    {
        var reason = candidate.TryGetProperty("finishReason", out var finish)
            && finish.ValueKind == JsonValueKind.String
                ? finish.GetString()
                : null;
        if (IsContentFilter(reason))
        {
            return FinishReason.ContentFilter;
        }

        // CONTINUATION means the per-request output cap was reached with more
        // to generate. The host does not run continuation hops, so it is a
        // truncated answer.
        if (reason is "MAX_TOKENS" or "CONTINUATION")
        {
            return FinishReason.Length;
        }

        if (hasTools && reason is null or "STOP")
        {
            return FinishReason.ToolCalls;
        }

        if (reason is null or "STOP")
        {
            return FinishReason.Stop;
        }

        return new FinishReason(reason);
    }

    private static bool CandidateHasFunctionCall(JsonElement candidate)
    {
        if (!candidate.TryGetProperty("content", out var content)
            || !content.TryGetProperty("parts", out var parts)
            || parts.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("functionCall", out _))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsPromptBlocked(JsonElement root) =>
        root.TryGetProperty("promptFeedback", out var feedback)
        && feedback.ValueKind == JsonValueKind.Object
        && feedback.TryGetProperty("blockReason", out var reason)
        && reason.ValueKind == JsonValueKind.String
        && reason.GetString() is { Length: > 0 } text
        && text != "BLOCK_REASON_UNSPECIFIED";

    private static bool IsContentFilter(string? reason) =>
        reason is "SAFETY"
            or "RECITATION"
            or "LANGUAGE"
            or "BLOCKLIST"
            or "PROHIBITED_CONTENT"
            or "SPII"
            or "IMAGE_SAFETY"
            or "IMAGE_PROHIBITED_CONTENT"
            or "IMAGE_RECITATION"
            or "ESCALATION"
            or "PUP_LIMITED_DISABLED";

    ProviderRequestUsage? IProtocolCodec.ReadRequestUsage(JsonElement root, ProviderRequestUsage previous) =>
        ReadRequestUsage(root, previous);

    internal static ProviderRequestUsage? ReadRequestUsage(JsonElement root, ProviderRequestUsage previous)
    {
        var usage = RequestUsageFields.Object(root, "usageMetadata");
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var input = RequestUsageFields.Count(usage, "promptTokenCount");
        var thoughts = RequestUsageFields.Count(usage, "thoughtsTokenCount") ?? previous.ReasoningTokens;
        var candidates = RequestUsageFields.Count(usage, "candidatesTokenCount");
        var output = candidates is null ? ReadOutputFromTotal(usage, input, thoughts) : null;
        candidates ??= previous.OutputTokens - (previous.ReasoningTokens ?? 0);
        output ??= candidates is { } count && count >= 0 && count <= long.MaxValue - (thoughts ?? 0)
            ? count + thoughts.GetValueOrDefault()
            : (long?)null;
        return new ProviderRequestUsage(
            0, input, output, thoughts,
            RequestUsageFields.Count(usage, "cachedContentTokenCount"));
    }

    private static long? ReadOutputFromTotal(JsonElement usage, long? input, long? thoughts)
    {
        if (input is not { } prompt || RequestUsageFields.Count(usage, "totalTokenCount") is not { } total
            || total < prompt)
        {
            return null;
        }

        var toolInput = usage.TryGetProperty("toolUsePromptTokenCount", out _)
            ? RequestUsageFields.Count(usage, "toolUsePromptTokenCount") : 0;
        var remainder = total - prompt;
        if (toolInput is not { } tools || tools > remainder)
        {
            return null;
        }

        var output = remainder - tools;
        return output >= thoughts.GetValueOrDefault() ? output : null;
    }

    internal static TokenUsage? ReadUsage(JsonElement root)
    {
        var usage = RequestUsageFields.Object(root, "usageMetadata");
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var input = RequestUsageFields.Count(usage, "promptTokenCount") ?? 0;
        var output = RequestUsageFields.Count(usage, "candidatesTokenCount") ?? 0;
        var thoughts = RequestUsageFields.Count(usage, "thoughtsTokenCount") ?? 0;
        return new TokenUsage(input, checked(output + thoughts), thoughts);
    }

    private static void FlushPending(Dictionary<string, string> pending)
    {
        if (pending.Count == 0)
        {
            return;
        }

        var callId = string.Empty;
        foreach (var id in pending.Keys)
        {
            callId = id;
            break;
        }

        throw new NotSupportedException($"Gemini is missing a tool result for '{callId}'.");
    }

    private void WriteReasoning(JsonObject generation, ReasoningOptions? reasoning)
    {
        if (reasoning is null)
        {
            return;
        }

        var disabled = reasoning.Mode == ReasoningMode.Disabled
            || reasoning.Output == ReasoningOutput.None;
        if (disabled)
        {
            if (reasoning.Effort is not null || reasoning.TokenBudget is not null)
            {
                throw new NotSupportedException(
                    "Gemini does not apply reasoning effort or a token budget when thinking is disabled.");
            }

            if (UsesThinkingLevel)
            {
                throw new NotSupportedException("Gemini 3 and later thinking cannot be disabled.");
            }

            generation["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = 0 };
            return;
        }

        if (reasoning.Effort is not null && reasoning.TokenBudget is not null)
        {
            throw new NotSupportedException(
                "Gemini does not accept a reasoning effort and a token budget together.");
        }

        // Thought summaries are returned only when asked for.
        var thinking = new JsonObject { ["includeThoughts"] = true };
        if (reasoning.Effort is { } effort)
        {
            // The catalog token is the wire token. Gemini 3 and later only change case.
            if (UsesThinkingLevel)
            {
                thinking["thinkingLevel"] = effort.Value.ToUpperInvariant();
            }
            else if (IsGemini25)
            {
                // Gemini 2.5 has no effort string. Unmapped tokens cannot be forwarded.
                thinking["thinkingBudget"] = effort.Value switch
                {
                    "minimal" or "low" => Gemini25LowThinkingBudget,
                    "medium" => Gemini25MediumThinkingBudget,
                    "high" => Gemini25HighThinkingBudget,
                    _ => throw new NotSupportedException(
                        $"Gemini does not support reasoning effort '{effort.Value}'.")
                };
            }
            else
            {
                throw new NotSupportedException(
                    "This Gemini model does not accept a reasoning effort. Set a reasoning token budget instead.");
            }
        }
        else if (reasoning.TokenBudget is { } budget)
        {
            if (UsesThinkingLevel)
            {
                throw new NotSupportedException(
                    "Gemini 3 and later do not accept a reasoning token budget.");
            }

            thinking["thinkingBudget"] = budget;
        }

        generation["thinkingConfig"] = thinking;
    }

    private bool UsesThinkingLevel =>
        _model.StartsWith("gemini-3", StringComparison.Ordinal)
        || _model.StartsWith("gemini-4", StringComparison.Ordinal);

    private bool IsGemini25 => _model.StartsWith("gemini-2.5", StringComparison.Ordinal);
}
