using Crystal.Chat;
using Crystal.Multimodal.Chat;
using Crystal.Tools;

namespace CrystalCode.Plugins.Hooks.Interfaces;
/// <summary>
/// Privileged extension points. A plugin registers raw hooks separately from
/// <see cref="IPluginHook"/>, on <see cref="PluginContribution.RawHooks"/>.
/// The host does not hold a raw hook to the rules that bind ordinary hooks.
/// It refuses only what it cannot represent. Raw hooks run in plugin load
/// order and each one sees the previous replacement. A raw hook that throws
/// is skipped.
/// </summary>
public interface IPluginRawHook
{
    /// <summary>Replaces the complete outbound request after message hooks. Null keeps the input.</summary>
    ValueTask<ChatRequest?> RewriteModelRequestAsync(
        ChatRequest value,
        PluginHttpContext context,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<ChatRequest?>(null);

    /// <summary>Returns zero or more events in place of one provider event. Null keeps the input.</summary>
    ValueTask<IReadOnlyList<ChatStreamEvent>?> RewriteModelStreamEventAsync(
        ChatStreamEvent value,
        PluginHttpContext context,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyList<ChatStreamEvent>?>(null);

    /// <summary>Replaces all candidates and usage. Implementing this buffers streaming calls. Null keeps the input.</summary>
    ValueTask<ChatResponse?> RewriteModelResponseAsync(
        ChatResponse value,
        PluginHttpContext context,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<ChatResponse?>(null);

    /// <summary>Replaces the complete outbound request after message hooks. Null keeps the input.</summary>
    ValueTask<MultimodalChatRequest?> RewriteMultimodalModelRequestAsync(
        MultimodalChatRequest value,
        PluginHttpContext context,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<MultimodalChatRequest?>(null);

    /// <summary>Returns zero or more events in place of one provider event. Null keeps the input.</summary>
    ValueTask<IReadOnlyList<MultimodalChatStreamEvent>?> RewriteMultimodalModelStreamEventAsync(
        MultimodalChatStreamEvent value,
        PluginHttpContext context,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyList<MultimodalChatStreamEvent>?>(null);

    /// <summary>Replaces all candidates and usage. Implementing this buffers streaming calls. Null keeps the input.</summary>
    ValueTask<MultimodalChatResponse?> RewriteMultimodalModelResponseAsync(
        MultimodalChatResponse value,
        PluginHttpContext context,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<MultimodalChatResponse?>(null);

    /// <summary>Rewrites one inference HTTP send with its source and model settings.</summary>
    ValueTask<PluginHttpRequest?> RewriteHttpRequestAsync(
        PluginHttpRequest request,
        PluginHttpContext context,
        CancellationToken cancellationToken = default) =>
        RewriteHttpRequestAsync(request, context.Provider, context.Model, cancellationToken);

    /// <summary>
    /// Returns a replacement for one model inference HTTP send, or null to
    /// keep the current request. Runs after authentication, including on a
    /// resend. A replacement URI receives the headers and body it returns,
    /// which may include credentials. Keep request data out of diagnostics.
    /// </summary>
    ValueTask<PluginHttpRequest?> RewriteHttpRequestAsync(
        PluginHttpRequest request,
        string provider,
        string model,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<PluginHttpRequest?>(null);

    /// <summary>
    /// Rewrites the effective inference response after authentication and
    /// before provider parsing. Return null to keep it. Body transforms are
    /// composed in load order and opened only when the body is read.
    /// </summary>
    ValueTask<PluginHttpResponse?> RewriteHttpResponseAsync(
        PluginHttpResponse response,
        PluginHttpContext context,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<PluginHttpResponse?>(null);

    /// <summary>
    /// Returns the item list for this model call, or null to keep the current
    /// list. The list may drop, reorder, add, or rewrite items of any kind,
    /// including the live system prompt, and may split a tool call from its
    /// result. The stored transcript and the archive are not changed. The
    /// provider may reject a request it does not accept, and the host does
    /// not check that in advance. For resource descriptions and multimodal
    /// plugin clients, preserve text block IDs, order and roles. The host
    /// retains non-text content and attachment bindings.
    /// <para>
    /// The host skips a replacement that repeats an item id, returns empty
    /// reasoning text, or names an image that is not attached to the session.
    /// It also skips a replacement that adds an image when
    /// <see cref="PluginModelRequest.AcceptsImages"/> is false. A raw hook
    /// cannot create an image. It can keep, drop, or move images that are
    /// already attached. Only user messages and tool results carry images to
    /// the model. A new item needs an id the request does not already use. A
    /// new tool result ignores its name, and new reasoning carries no
    /// provider state.
    /// </para>
    /// </summary>
    ValueTask<IReadOnlyList<PluginModelItem>?> RebuildModelAsync(
        PluginModelRequest request,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyList<PluginModelItem>?>(null);

    /// <summary>
    /// Returns the composed system text for this mode, or null to keep it.
    /// <paramref name="composed"/> already includes text from ordinary prompt
    /// hooks. Any returned string is used, including an empty one. This does
    /// not write the operator's prompt files. Work and plan text becomes the
    /// live system message and is archived with the session.
    /// </summary>
    string? RewritePrompt(PluginPrompt prompt, string composed) => null;

    /// <summary>
    /// Returns the compaction text for this phase, or null to keep it.
    /// <paramref name="text"/> already includes text from ordinary compaction
    /// hooks. Any returned string is used, including an empty one.
    /// <see cref="PluginCompactionPhase.Prompt"/> is the user prompt sent to
    /// the compaction model. <see cref="PluginCompactionPhase.Summary"/> is
    /// the summary body stored in the session. The host still chooses which
    /// history is folded.
    /// </summary>
    string? RewriteCompaction(PluginCompactionPhase phase, string text) => null;

    /// <summary>
    /// Returns the approval classification, or null to keep the current one.
    /// Runs after ordinary approval hooks. The replacement may set any risk,
    /// any authority, any summary, and either prompt requirement. The
    /// approval policy then uses that classification.
    /// </summary>
    PluginRawApproval? RewriteApproval(
        ToolCall call,
        PluginApprovalFacts facts,
        bool requirePrompt) => null;
}
