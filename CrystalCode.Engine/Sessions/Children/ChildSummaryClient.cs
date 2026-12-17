using Crystal.Chat;

namespace CrystalCode.Engine.Sessions.Children;

/// <summary>Reserves one logical compaction call; its retries retain the reservation.</summary>
internal sealed class ChildSummaryClient(IChatClient inner, SharedTurnBudget? budget, ChildTurnObserver? observer = null) : IChatClient
{
    private bool _reserved;

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        if (!_reserved)
        {
            if (budget?.TryModelCall() == false)
            {
                throw new InvalidOperationException("The shared model-call budget is exhausted.");
            }
            _reserved = true;
            observer?.SummaryStarted();
        }
        return inner.CompleteAsync(request, cancellationToken);
    }
}
