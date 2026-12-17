using System.Runtime.CompilerServices;

using Crystal;
using Crystal.Agents;
using Crystal.Chat;
using Crystal.Harness;

namespace CrystalCode.Engine.Sessions.Children;

internal sealed class ChildAgent(StreamingTurn turn, ChildTurnObserver observer) : IAgent
{
    public async Task InvokeAsync(string agent, Guid invocation, IReadOnlyList<ChatItem> items, CancellationToken cancellationToken)
    {
        var name = new AgentName(agent);
        var harness = new AgentHarness([new AgentRegistration(name, this)])
            .CreateSession(Guid.NewGuid(), new HarnessLimits(0, null, null, null), cancellationToken);
        await harness.InvokeAsync(new AgentInvocationRequest(invocation, name, items, AgentRunLimits.Unlimited), cancellationToken);
    }

    public async Task<AgentRunResult> RunAsync(AgentRunRequest request, CancellationToken cancellationToken = default)
    {
        var result = await turn.RunAsync(request.Items, cancellationToken);
        observer.Completed(result);
        return new AgentRunResult(request.RunId, result.Transcript,
            new AgentRunStopReason(result.StopReason.Value), result.ModelCallCount, result.ToolCallCount,
            result.AccumulatedUsage, result.StopReason == TurnStopReason.Completed ? FinishReason.Stop : null);
    }

    public async IAsyncEnumerable<AgentRunEvent> StreamAsync(AgentRunRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new AgentRunCompletedEvent(request.RunId, 0, await RunAsync(request, cancellationToken));
    }
}
