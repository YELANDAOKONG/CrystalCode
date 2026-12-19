using System.Runtime.CompilerServices;

using Crystal.Chat;

using CrystalCode.Plugins.Hooks;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>Applies model hooks to auxiliary requests without changing the shared turn client.</summary>
internal sealed class HookedChatClient(
    IStreamingChatClient inner,
    PluginHookPipeline hooks,
    PluginModelPurpose purpose) : IStreamingChatClient, IDisposable
{
    private static readonly Dictionary<int, string> NoMedia = [];

    internal IStreamingChatClient Inner => inner;

    public async Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        var prepared = await PrepareAsync(request, cancellationToken);
        var response = await inner.CompleteAsync(prepared, cancellationToken);
        await ReportAsync(response, cancellationToken);
        return response;
    }

    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
        ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var prepared = await PrepareAsync(request, cancellationToken);
        var observer = hooks.ObserveResponses ? new ModelStreamObserver(hooks, purpose) : null;
        await foreach (var item in inner.StreamAsync(prepared, cancellationToken))
        {
            observer?.Apply(item);
            yield return item;
        }

        if (observer is not null)
        {
            await observer.CompleteAsync(cancellationToken);
        }
    }

    public void Dispose() => (inner as IDisposable)?.Dispose();

    private async Task<ChatRequest> PrepareAsync(ChatRequest request, CancellationToken token)
    {
        var items = await hooks.PrepareModelAsync(purpose, request.Items, NoMedia, false, token);
        return ReferenceEquals(items, request.Items)
            ? request
            : new ChatRequest(items, request.Tools, request.Reasoning, request.JsonOutput);
    }

    private async ValueTask ReportAsync(ChatResponse response, CancellationToken token)
    {
        if (response.Candidates.Count > 0)
        {
            var candidate = response.Candidates[0];
            await hooks.OnModelResponseAsync(purpose, candidate.FinishReason, candidate.Items, response.Usage, NoMedia, token);
        }
    }
}
