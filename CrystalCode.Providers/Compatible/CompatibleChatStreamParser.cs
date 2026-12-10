using System.Text;
using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Plugins.Clients;

namespace CrystalCode.Providers.Compatible;

internal sealed class CompatibleChatStreamParser
{
    private readonly CompatibleProfile _profile;
    private readonly Dictionary<int, CandidateAssembly> _candidates = [];
    private ProviderRequestUsage _pendingUsage = new(0);

    public CompatibleChatStreamParser(CompatibleProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        _profile = profile;
    }

    public bool IsComplete =>
        _candidates.Count > 0
        && _candidates.Values.All(static candidate => candidate.Completed);

    public IReadOnlyList<ChatStreamEvent> Parse(string data, Action<JsonElement>? observe = null)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data);
        }
        catch (JsonException exception)
        {
            throw _profile.Faults.Create(
                $"{_profile.VendorName} chat stream contained a chunk that was not valid JSON.",
                innerException: exception);
        }

        using (document)
        {
            observe?.Invoke(document.RootElement);
            return Parse(document.RootElement);
        }
    }

    public IReadOnlyList<ChatStreamEvent> Parse(JsonElement root)
    {
        if (CompatibleWire.TryReadError(root, out var code, out var providerMessage))
        {
            throw _profile.Faults.FromStreamError(
                _profile.VendorName,
                code,
                providerMessage);
        }

        var events = new List<ChatStreamEvent>();

        if (root.TryGetProperty("choices", out var choices)
            && choices.ValueKind == JsonValueKind.Array)
        {
            foreach (var choice in choices.EnumerateArray())
            {
                ParseChoice(choice, events);
            }
        }

        if (CompatibleWire.ReadStreamUsage(root, _profile.Faults) is { } usage)
        {
            // Some vendors (for example SiliconFlow) attach usage to several
            // chunks of one stream. The final snapshot carries the totals.
            // A gateway can omit fields that were already reported.
            _pendingUsage = _pendingUsage with
            {
                InputTokens = usage.InputTokens ?? _pendingUsage.InputTokens,
                OutputTokens = usage.OutputTokens ?? _pendingUsage.OutputTokens,
                ReasoningTokens = usage.ReasoningTokens ?? _pendingUsage.ReasoningTokens
            };
        }

        return events;
    }

    public TokenUsage? TakeUsage()
    {
        var usage = _pendingUsage;
        _pendingUsage = new ProviderRequestUsage(0);
        return usage.InputTokens is { } input && usage.OutputTokens is { } output
            ? new TokenUsage(input, output, usage.ReasoningTokens)
            : null;
    }

    private void ParseChoice(JsonElement choice, List<ChatStreamEvent> events)
    {
        if (!CompatibleWire.TryReadInt64(choice, "index", out var rawIndex))
        {
            rawIndex = 0;
        }

        var candidateIndex = checked((int)rawIndex);
        var assembly = GetOrAdd(candidateIndex);

        if (choice.TryGetProperty("delta", out var delta)
            && delta.ValueKind == JsonValueKind.Object)
        {
            ParseDelta(assembly, delta, events);
        }

        if (CompatibleWire.TryReadString(choice, "finish_reason", out var finishReason)
            && !string.IsNullOrWhiteSpace(finishReason))
        {
            var reason = assembly.Refused
                ? FinishReason.ContentFilter
                : CompatibleWire.ReadFinishReason(finishReason);
            if (assembly.Completed)
            {
                // OpenRouter and some upstreams repeat the same finish reason on a
                // later chunk, often the usage snapshot. A different reason is a
                // broken stream.
                if (assembly.Finish == reason)
                {
                    return;
                }

                throw _profile.Faults.Create(
                    $"{_profile.VendorName} chat stream completed a candidate more than once.");
            }

            assembly.Completed = true;
            assembly.Finish = reason;
            if (assembly.Reasoning.Length > 0
                && assembly.ReasoningItemIndex is { } reasoningIndex
                && _profile.ReasoningStateFormat is not null)
            {
                events.Add(
                    new ChatReasoningStateReceived(
                        candidateIndex,
                        reasoningIndex,
                        CompatibleWire.CreateReasoningState(
                            _profile.ReasoningStateFormat,
                            assembly.Reasoning.ToString())));
            }

            events.Add(new ChatCandidateCompleted(candidateIndex, reason));
        }
    }

    private static void ParseDelta(
        CandidateAssembly assembly,
        JsonElement delta,
        List<ChatStreamEvent> events)
    {
        if (CompatibleWire.TryReadString(delta, "reasoning_content", out var reasoning)
            && reasoning is not null)
        {
            if (reasoning.Length > 0 || assembly.ReasoningItemIndex is not null)
            {
                assembly.ReasoningItemIndex ??= assembly.NextItemIndex++;
                assembly.Reasoning.Append(reasoning);
                events.Add(
                    new ChatReasoningTextDelta(
                        assembly.CandidateIndex,
                        assembly.ReasoningItemIndex.Value,
                        textSegmentIndex: 0,
                        ReasoningTextKind.Trace,
                        reasoning));
            }
        }

        if (CompatibleWire.TryReadString(delta, "content", out var content)
            && content is not null)
        {
            // An empty content delta, usually the role chunk that opens the
            // stream, must not claim an item index. It would sort before any
            // reasoning or tool call that follows and reorder the transcript.
            var isEmptyOpening = content.Length == 0 && assembly.ContentItemIndex is null;
            if (!isEmptyOpening)
            {
                assembly.ContentItemIndex ??= assembly.NextItemIndex++;
                events.Add(
                    new ChatTextDelta(
                        assembly.CandidateIndex,
                        assembly.ContentItemIndex.Value,
                        ChatRole.Assistant,
                        content));
            }
        }

        if (CompatibleWire.TryReadString(delta, "refusal", out var refusal)
            && !string.IsNullOrEmpty(refusal))
        {
            assembly.Refused = true;
            assembly.ContentItemIndex ??= assembly.NextItemIndex++;
            events.Add(
                new ChatTextDelta(
                    assembly.CandidateIndex,
                    assembly.ContentItemIndex.Value,
                    ChatRole.Assistant,
                    refusal));
        }

        if (delta.TryGetProperty("tool_calls", out var toolCalls)
            && toolCalls.ValueKind == JsonValueKind.Array)
        {
            foreach (var toolCall in toolCalls.EnumerateArray())
            {
                ParseToolCallDelta(assembly, toolCall, events);
            }
        }
    }

    private static void ParseToolCallDelta(
        CandidateAssembly assembly,
        JsonElement toolCall,
        List<ChatStreamEvent> events)
    {
        if (!CompatibleWire.TryReadInt64(toolCall, "index", out var rawIndex))
        {
            rawIndex = 0;
        }

        var providerIndex = checked((int)rawIndex);
        if (!assembly.ToolCallItemIndexes.TryGetValue(providerIndex, out var itemIndex))
        {
            itemIndex = assembly.NextItemIndex++;
            assembly.ToolCallItemIndexes[providerIndex] = itemIndex;
        }

        var callIdDelta = ReadDeltaString(toolCall, "id");
        var nameDelta = "";
        var argumentsDelta = "";
        if (toolCall.TryGetProperty("function", out var function)
            && function.ValueKind == JsonValueKind.Object)
        {
            nameDelta = ReadDeltaString(function, "name");
            argumentsDelta = ReadDeltaString(function, "arguments");
        }

        events.Add(
            new ChatToolCallDelta(
                assembly.CandidateIndex,
                itemIndex,
                callIdDelta,
                nameDelta,
                argumentsDelta,
                ToolInputKind.Json));
    }

    private static string ReadDeltaString(JsonElement element, string name)
    {
        if (!CompatibleWire.TryReadString(element, name, out var value) || value is null)
        {
            return "";
        }

        return value;
    }

    private CandidateAssembly GetOrAdd(int candidateIndex)
    {
        if (_candidates.TryGetValue(candidateIndex, out var assembly))
        {
            return assembly;
        }

        assembly = new CandidateAssembly(candidateIndex);
        _candidates[candidateIndex] = assembly;
        return assembly;
    }

    private sealed class CandidateAssembly
    {
        public CandidateAssembly(int candidateIndex)
        {
            CandidateIndex = candidateIndex;
        }

        public int CandidateIndex { get; }

        public int NextItemIndex { get; set; }

        public int? ReasoningItemIndex { get; set; }

        public int? ContentItemIndex { get; set; }

        public StringBuilder Reasoning { get; } = new();

        public Dictionary<int, int> ToolCallItemIndexes { get; } = [];

        public bool Completed { get; set; }

        public bool Refused { get; set; }

        public FinishReason? Finish { get; set; }
    }
}
