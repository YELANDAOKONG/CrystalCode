using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;

using CrystalCode.Engine.Sessions;
using CrystalCode.Plugins.Hooks;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>Observing a plugin client's stream must not restrict the events it can consume.</summary>
internal sealed class ModelStreamObserver(PluginHookPipeline hooks, PluginModelPurpose purpose)
{
    private static readonly Dictionary<int, string> NoMedia = [];
    private ChatStreamAssembler? _assembler = new();

    public void Apply(MultimodalChatStreamEvent item)
    {
        if (_assembler is null || item is MultimodalMessageContentReceived { Content: not TextContent }
            or MultimodalReasoningContentReceived { Content: not TextContent } or MultimodalToolCallContentReceived)
        {
            return;
        }

        try
        {
            if (MultimodalStreamAdapter.Convert(item) is { } converted)
            {
                Apply(converted);
            }
        }
        catch (NotSupportedException)
        {
            _assembler = null;
        }
    }

    public void Apply(ChatStreamEvent item)
    {
        try
        {
            _assembler?.Apply(item);
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            _assembler = null;
        }
    }

    public ValueTask CompleteAsync(CancellationToken token)
    {
        if (_assembler is null)
        {
            return ValueTask.CompletedTask;
        }

        ChatResponse response;
        try
        {
            response = _assembler.ToResponse();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return ValueTask.CompletedTask;
        }

        var candidate = response.Candidates[0];
        return hooks.OnModelResponseAsync(purpose, candidate.FinishReason, candidate.Items, response.Usage, NoMedia, token);
    }
}
