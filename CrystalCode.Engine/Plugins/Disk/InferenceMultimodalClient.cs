using System.Runtime.CompilerServices;

using Crystal.Multimodal.Chat;

namespace CrystalCode.Engine.Plugins.Disk;

internal sealed class InferenceMultimodalClient(IStreamingMultimodalChatClient inner, PluginHttpHooks inference)
    : MultimodalClientDecorator(inner)
{
    protected override async Task<MultimodalChatResponse> SendAsync(
        MultimodalChatRequest request,
        Func<MultimodalChatRequest, CancellationToken, Task<MultimodalChatResponse>> send,
        CancellationToken token)
    {
        var hooks = inference.Pipeline;
        var context = inference.StartModel(false, true, request.Reasoning);
        if (hooks.InsideModelHook)
        {
            return await send(request, token);
        }

        request = await hooks.RewriteAsync(request, "multimodal request",
            (hook, value) => hook.RewriteMultimodalModelRequestAsync(value, context, token), token);
        context = inference.Prepared(context, request.Reasoning);
        var response = await send(request, token);
        return await hooks.FinishAsync(response, context, token);
    }

    public override async IAsyncEnumerable<MultimodalChatStreamEvent> StreamAsync(
        MultimodalChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var hooks = inference.Pipeline;
        var context = inference.StartModel(true, true, request.Reasoning);
        if (hooks.InsideModelHook)
        {
            await foreach (var item in Inner.StreamAsync(request, cancellationToken))
            {
                yield return item;
            }
            yield break;
        }

        request = await hooks.RewriteAsync(request, "multimodal request",
            (hook, value) => hook.RewriteMultimodalModelRequestAsync(value, context, cancellationToken), cancellationToken);
        context = inference.Prepared(context, request.Reasoning);
        List<MultimodalChatStreamEvent>? buffer = hooks.BufferMultimodal ? [] : null;
        await foreach (var item in Inner.StreamAsync(request, cancellationToken))
        {
            if (!hooks.RewriteMediaEvents)
            {
                if (buffer is null)
                {
                    yield return item;
                }
                else
                {
                    buffer.Add(item);
                }
                continue;
            }

            var events = await hooks.EventsAsync(item,
                (hook, value) => hook.RewriteMultimodalModelStreamEventAsync(value, context, cancellationToken), cancellationToken);
            foreach (var next in events)
            {
                if (buffer is null)
                {
                    yield return next;
                }
                else
                {
                    buffer.Add(next);
                }
            }
        }

        if (buffer is not null)
        {
            var response = await hooks.FinishAsync(MultimodalResponseStream.Assemble(buffer), context, cancellationToken);
            foreach (var item in MultimodalResponseStream.Replay(response))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return item;
            }
        }
    }
}
