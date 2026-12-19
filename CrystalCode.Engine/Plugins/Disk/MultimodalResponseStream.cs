using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>Preserves typed blocks, reasoning state and tool inputs across a buffered response rewrite.</summary>
internal static class MultimodalResponseStream
{
    internal static MultimodalChatResponse Assemble(IReadOnlyList<MultimodalChatStreamEvent> events)
    {
        var candidates = new List<MultimodalChatCandidate>();
        foreach (var group in events.OfType<MultimodalChatCandidateStreamEvent>()
            .GroupBy(item => item.CandidateIndex).OrderBy(group => group.Key))
        {
            var completed = group.OfType<MultimodalChatCandidateCompleted>().Single();
            var items = group.OfType<MultimodalChatItemStreamEvent>()
                .GroupBy(item => item.ItemIndex).OrderBy(group => group.Key).Select(AssembleItem);
            candidates.Add(new MultimodalChatCandidate(items, completed.FinishReason));
        }

        return new MultimodalChatResponse(candidates, events.OfType<MultimodalChatUsageReceived>().LastOrDefault()?.Usage);
    }

    private static MultimodalChatItem AssembleItem(IEnumerable<MultimodalChatItemStreamEvent> events)
    {
        var messages = new SortedDictionary<int, MultimodalContent>();
        var reasoning = new SortedDictionary<int, MultimodalReasoningPart>();
        var tools = events.OfType<MultimodalToolCallDelta>().ToArray();
        if (tools.Length > 0)
        {
            return new MultimodalToolCall(
                string.Concat(tools.Select(tool => tool.CallIdDelta)),
                string.Concat(tools.Select(tool => tool.NameDelta)),
                string.Concat(tools.Select(tool => tool.ArgumentsDelta)),
                tools.Select(tool => tool.InputKind).Distinct().Single(),
                events.OfType<MultimodalToolCallContentReceived>().OrderBy(item => item.ContentIndex).Select(item => item.Content));
        }

        foreach (var group in events.OfType<MultimodalMessageTextDelta>().GroupBy(item => item.ContentIndex))
        {
            messages.Add(group.Key, new TextContent(string.Concat(group.Select(item => item.Text))));
        }
        foreach (var item in events.OfType<MultimodalMessageContentReceived>())
        {
            messages.Add(item.ContentIndex, item.Content);
        }
        if (messages.Count > 0 || events.OfType<MultimodalMessageStarted>().Any())
        {
            var role = events.OfType<MultimodalMessageStarted>().SingleOrDefault()?.Role ?? MultimodalChatRole.Assistant;
            return new MultimodalMessage(role, messages.Values);
        }

        foreach (var group in events.OfType<MultimodalReasoningTextDelta>().GroupBy(item => item.PartIndex))
        {
            reasoning.Add(group.Key, new MultimodalReasoningPart(
                new TextContent(string.Concat(group.Select(item => item.Text))),
                group.Select(item => item.Kind).Distinct().Single()));
        }
        foreach (var item in events.OfType<MultimodalReasoningContentReceived>())
        {
            reasoning.Add(item.PartIndex, new MultimodalReasoningPart(item.Content, item.Kind));
        }
        var state = events.OfType<MultimodalReasoningStateReceived>().SingleOrDefault()?.State;
        return new MultimodalReasoningItem(new MultimodalReasoningContent(reasoning.Values, state));
    }

    internal static IEnumerable<MultimodalChatStreamEvent> Replay(MultimodalChatResponse response)
    {
        foreach (var (candidateIndex, candidate) in response.Candidates.Index())
        {
            foreach (var (index, item) in candidate.Items.Index())
            {
                switch (item)
                {
                    case MultimodalMessage message:
                        yield return new MultimodalMessageStarted(candidateIndex, index, message.Role);
                        foreach (var (part, content) in message.Contents.Index())
                        {
                            yield return new MultimodalMessageContentReceived(candidateIndex, index, part, content);
                        }
                        break;
                    case MultimodalReasoningItem reasoning:
                        foreach (var (part, value) in reasoning.Content.Parts.Index())
                        {
                            yield return new MultimodalReasoningContentReceived(candidateIndex, index, part, value.Kind, value.Content);
                        }
                        if (reasoning.Content.State is { } state)
                        {
                            yield return new MultimodalReasoningStateReceived(candidateIndex, index, state);
                        }
                        break;
                    case MultimodalToolCall call:
                        yield return new MultimodalToolCallDelta(candidateIndex, index, call.CallId, call.Name, call.Arguments, call.InputKind);
                        foreach (var (part, content) in call.Contents.Index())
                        {
                            yield return new MultimodalToolCallContentReceived(candidateIndex, index, part, content);
                        }
                        break;
                    default:
                        throw new NotSupportedException("The response contains an item without a streaming representation.");
                }
            }
            yield return new MultimodalChatCandidateCompleted(candidateIndex, candidate.FinishReason);
        }
        if (response.Usage is { } usage)
        {
            yield return new MultimodalChatUsageReceived(usage);
        }
    }
}
