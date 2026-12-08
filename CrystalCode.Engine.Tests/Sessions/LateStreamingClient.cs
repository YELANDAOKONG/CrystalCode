using System.Runtime.CompilerServices;

using Crystal;
using Crystal.Chat;

namespace CrystalCode.Engine.Tests.Sessions;

/// <summary>Returns a late reply even after cancellation, to exercise generation checks.</summary>
internal sealed class LateStreamingClient : IStreamingChatClient
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Started => _started.Task;

    public void Release() => _release.TrySetResult();

    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
        ChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        _started.TrySetResult();
        await _release.Task;
        yield return new ChatTextDelta(0, 0, ChatRole.Assistant, "Old answer");
        yield return new ChatCandidateCompleted(0, FinishReason.Stop);
    }

    public Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This client only streams.");
}
