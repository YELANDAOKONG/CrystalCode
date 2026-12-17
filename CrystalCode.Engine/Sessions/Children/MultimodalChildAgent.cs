using System.Runtime.CompilerServices;

using Crystal;
using Crystal.Chat;
using Crystal.Multimodal.Agents;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Harness;

using CrystalCode.Engine.Sessions.Transcripts;

namespace CrystalCode.Engine.Sessions.Children;

internal sealed class MultimodalChildAgent(
    MultimodalChatCapabilities capabilities,
    MultimodalStreamingTurn turn,
    ChildTurnObserver observer,
    IReadOnlyList<ChatItem> items,
    IDictionary<int, ImageAttachment> images) : IMultimodalAgent
{
    public MultimodalChatCapabilities Capabilities => capabilities;

    public async Task InvokeAsync(string agent, Guid invocation, CancellationToken cancellationToken)
    {
        var name = new MultimodalAgentName(agent);
        var harness = new MultimodalAgentHarness([new MultimodalAgentRegistration(name, this)])
            .CreateSession(Guid.NewGuid(), new MultimodalHarnessLimits(0, null, null, null), cancellationToken);
        await harness.InvokeAsync(new MultimodalAgentInvocationRequest(invocation, name,
            MultimodalTranscript.Convert(items, images), MultimodalAgentRunLimits.Unlimited), cancellationToken);
    }

    public async Task<MultimodalAgentRunResult> RunAsync(MultimodalAgentRunRequest request,
        CancellationToken cancellationToken = default)
    {
        var result = await turn.RunAsync(items, cancellationToken);
        observer.Completed(result);
        return new MultimodalAgentRunResult(request.RunId, MultimodalTranscript.Convert(result.Transcript, images),
            new MultimodalAgentRunStopReason(result.StopReason.Value), result.ModelCallCount, result.ToolCallCount,
            result.AccumulatedUsage, result.StopReason == TurnStopReason.Completed ? FinishReason.Stop : null);
    }

    public async IAsyncEnumerable<MultimodalAgentRunEvent> StreamAsync(MultimodalAgentRunRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new MultimodalAgentRunCompletedEvent(request.RunId, 0, await RunAsync(request, cancellationToken));
    }
}
