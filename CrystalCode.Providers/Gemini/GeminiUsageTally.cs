using System.Text.Json;

using Crystal;

using CrystalCode.Plugins.Clients;
using CrystalCode.Providers.Protocol;

namespace CrystalCode.Providers.Gemini;

internal sealed class GeminiUsageTally
{
    private long? _promptTokens;
    private long? _candidateTokens;
    private long? _thoughtTokens;
    private long? _totalTokens;
    private long? _cacheReadTokens;
    private long? _toolPromptTokens;
    private bool _toolPromptReported;
    private bool _promptBlocked;
    private bool _preferTotal;

    public bool Add(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        _promptBlocked |= GeminiCodec.IsPromptBlocked(root);
        var usage = RequestUsageFields.Object(root, "usageMetadata");
        if (usage.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        _promptTokens = RequestUsageFields.Count(usage, "promptTokenCount") ?? _promptTokens;
        var candidates = RequestUsageFields.Count(usage, "candidatesTokenCount");
        var total = RequestUsageFields.Count(usage, "totalTokenCount");
        if (candidates.HasValue || total.HasValue)
        {
            _preferTotal = candidates is null;
            _candidateTokens = candidates ?? _candidateTokens;
            _totalTokens = total ?? _totalTokens;
        }

        _thoughtTokens = RequestUsageFields.Count(usage, "thoughtsTokenCount") ?? _thoughtTokens;
        _cacheReadTokens = RequestUsageFields.Count(usage, "cachedContentTokenCount") ?? _cacheReadTokens;
        _toolPromptReported |= usage.TryGetProperty("toolUsePromptTokenCount", out _);
        _toolPromptTokens = RequestUsageFields.Count(usage, "toolUsePromptTokenCount") ?? _toolPromptTokens;
        return true;
    }

    public TokenUsage? ToUsage() => _promptTokens is { } input && OutputTokens() is { } output
        ? new TokenUsage(input, output, _thoughtTokens)
        : null;

    public ProviderRequestUsage? ReadRequestUsage(JsonElement root, ProviderRequestUsage _) => Add(root)
        ? new ProviderRequestUsage(0, _promptTokens, OutputTokens(), _thoughtTokens, _cacheReadTokens)
        : null;

    private long? OutputTokens()
    {
        var thoughts = _thoughtTokens.GetValueOrDefault();
        var fromCandidates = _candidateTokens is { } candidates && candidates <= long.MaxValue - thoughts
            ? candidates + thoughts : (long?)null;
        var fromTotal = OutputFromTotal(thoughts);
        // A newer total can advance the output after a chunk that reported candidates.
        var output = _preferTotal ? fromTotal ?? fromCandidates : fromCandidates ?? fromTotal;
        return output ?? (_promptBlocked ? thoughts : null);
    }

    private long? OutputFromTotal(long thoughts)
    {
        // The generation total includes provider-side tool prompt tokens.
        var toolPrompt = _toolPromptReported ? _toolPromptTokens : 0;
        if (_promptTokens is { } input && _totalTokens is { } total && total >= input
            && toolPrompt is { } tools && tools <= total - input)
        {
            var output = total - input - tools;
            if (output >= thoughts)
            {
                return output;
            }
        }

        return null;
    }
}
