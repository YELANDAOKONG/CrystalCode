using System.Runtime.CompilerServices;

using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Sessions;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>Intercepts the final Crystal request and the events consumed by every front end.</summary>
internal sealed class InferenceChatClient(IStreamingChatClient inner, PluginHttpHooks inference)
    : IStreamingChatClient, IDisposable
{
    public async Task<ChatResponse> CompleteAsync(ChatRequest request, CancellationToken cancellationToken = default)
    {
        var hooks = inference.Pipeline;
        var context = inference.StartModel(false, false, request.Reasoning);
        if (hooks.InsideModelHook)
        {
            return await inner.CompleteAsync(request, cancellationToken);
        }

        request = await hooks.RewriteAsync(request, "model request",
            (hook, value) => hook.RewriteModelRequestAsync(value, context, cancellationToken), cancellationToken);
        context = inference.Prepared(context, request.Reasoning);
        var response = await inner.CompleteAsync(request, cancellationToken);
        return await hooks.FinishAsync(response, context, cancellationToken);
    }

    public async IAsyncEnumerable<ChatStreamEvent> StreamAsync(
        ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var hooks = inference.Pipeline;
        var context = inference.StartModel(true, false, request.Reasoning);
        if (hooks.InsideModelHook)
        {
            await foreach (var item in inner.StreamAsync(request, cancellationToken))
            {
                yield return item;
            }
            yield break;
        }

        request = await hooks.RewriteAsync(request, "model request",
            (hook, value) => hook.RewriteModelRequestAsync(value, context, cancellationToken), cancellationToken);
        context = inference.Prepared(context, request.Reasoning);
        var buffer = hooks.BufferText ? new ChatStreamAssembler() : null;
        await foreach (var item in inner.StreamAsync(request, cancellationToken))
        {
            if (!hooks.RewriteTextEvents)
            {
                if (buffer is null)
                {
                    yield return item;
                }
                else
                {
                    buffer.Apply(item);
                }
                continue;
            }

            var events = await hooks.EventsAsync(item,
                (hook, value) => hook.RewriteModelStreamEventAsync(value, context, cancellationToken), cancellationToken);
            foreach (var next in events)
            {
                if (buffer is null)
                {
                    yield return next;
                }
                else
                {
                    buffer.Apply(next);
                }
            }
        }

        if (buffer is not null)
        {
            var response = await hooks.FinishAsync(buffer.ToResponse(), context, cancellationToken);
            foreach (var item in Replay(response))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }
        }
    }

    internal static IEnumerable<ChatStreamEvent> Replay(ChatResponse response)
    {
        foreach (var (candidateIndex, candidate) in response.Candidates.Index())
        {
            foreach (var (index, item) in candidate.Items.Index())
            {
                switch (item)
                {
                    case ChatMessage message:
                        yield return new ChatTextDelta(candidateIndex, index, message.Role, message.Text);
                        break;
                    case ChatReasoningItem reasoning:
                        foreach (var (part, text) in reasoning.Content.TextSegments.Index())
                        {
                            yield return new ChatReasoningTextDelta(candidateIndex, index, part, text.Kind, text.Text);
                        }
                        if (reasoning.Content.State is { } state)
                        {
                            yield return new ChatReasoningStateReceived(candidateIndex, index, state);
                        }
                        break;
                    case ToolCall call:
                        yield return new ChatToolCallDelta(candidateIndex, index, call.CallId, call.Name, call.Arguments, call.InputKind);
                        break;
                    default:
                        throw new NotSupportedException("The response contains an item without a streaming representation.");
                }
            }
            yield return new ChatCandidateCompleted(candidateIndex, candidate.FinishReason);
        }
        if (response.Usage is { } usage)
        {
            yield return new ChatUsageReceived(usage);
        }
    }

    public void Dispose() => (inner as IDisposable)?.Dispose();
}
