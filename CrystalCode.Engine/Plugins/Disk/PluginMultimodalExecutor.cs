using Crystal.Multimodal;
using Crystal.Multimodal.Tools;
using Crystal.Tools;

using CrystalCode.Engine.Tools.Resources;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>
/// Rewrites multimodal calls before the host executor approves them, then rewrites results.
/// </summary>
internal sealed class PluginMultimodalExecutor : IMultimodalToolExecutor
{
    private readonly IMultimodalToolExecutor _inner;
    private readonly PluginHookPipeline _hooks;

    public PluginMultimodalExecutor(IMultimodalToolExecutor inner, PluginHookPipeline hooks)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(hooks);
        _inner = inner;
        _hooks = hooks;
    }

    public IReadOnlyList<ToolDefinition> Definitions => _inner.Definitions;

    public async Task<IReadOnlyList<MultimodalToolResult>> ExecuteAsync(
        IEnumerable<MultimodalToolCall> calls,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calls);
        var rewritten = new List<MultimodalToolCall>();
        foreach (var call in calls)
        {
            ArgumentNullException.ThrowIfNull(call);
            var next = await _hooks.OnToolCallAsync(
                new ToolCall(
                    call.CallId,
                    call.Name,
                    call.Arguments,
                    call.InputKind),
                cancellationToken);
            rewritten.Add(new MultimodalToolCall(
                next.CallId,
                next.Name,
                next.Arguments,
                next.InputKind,
                call.Contents));
        }

        var results = await _inner.ExecuteAsync(rewritten, cancellationToken);
        if (results.Count != rewritten.Count)
        {
            return results;
        }

        var output = new List<MultimodalToolResult>(results.Count);
        for (var index = 0; index < results.Count; index++)
        {
            var call = new ToolCall(
                rewritten[index].CallId,
                rewritten[index].Name,
                rewritten[index].Arguments,
                rewritten[index].InputKind);
            var original = results[index];
            var next = await _hooks.OnToolResultAsync(
                call,
                PluginToolResults.From(original),
                cancellationToken);
            var notes = new List<string>();
            var transformed = PluginToolResults.ToMultimodal(original.CallId, next, notes);
            if (next.Success && original.Status == MultimodalToolResultStatus.Success
                && call.Name is ViewResourceTool.AudioToolName or ViewResourceTool.VideoToolName or ViewResourceTool.DocumentToolName)
            {
                // The hook contract exposes text and images. Keep native view results alongside them.
                transformed = new MultimodalToolResult(transformed.CallId,
                    transformed.Contents.Concat(original.Contents.Where(content => (call.Name, content) is
                        (ViewResourceTool.AudioToolName, AudioContent)
                        or (ViewResourceTool.VideoToolName, VideoContent)
                        or (ViewResourceTool.DocumentToolName, FileContent))), transformed.Status);
            }

            output.Add(transformed);
            foreach (var note in notes)
            {
                _hooks.ReportDetail(note);
            }
        }

        return output;
    }
}
