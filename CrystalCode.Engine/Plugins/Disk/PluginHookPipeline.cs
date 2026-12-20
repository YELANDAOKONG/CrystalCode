using Crystal;
using Crystal.Chat;
using Crystal.Multimodal;
using Crystal.Multimodal.Chat;
using Crystal.Multimodal.Tools;
using Crystal.Tools;

using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Sessions;
using CrystalCode.Plugins.Approvals;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Hooks.Interfaces;

namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>
/// Runs plugin hooks in load order. A hook that throws is skipped and reported.
/// Raw hooks run before ordinary model hooks and are not held to their rules.
/// </summary>
internal sealed class PluginHookPipeline
{
    private readonly IReadOnlyList<IPluginHook> _hooks;
    private readonly IReadOnlyList<IPluginRawHook> _rawHooks;
    private readonly IReadOnlyDictionary<IPluginRawHook, string>? _rawHookOwners;
    private readonly Action<string>? _report;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly object _rawGate = new();
    private string? _rawNote;
    private readonly AsyncLocal<bool> _insideModelHook = new();

    internal bool HasModelHooks => _hooks.Count != 0 || _rawHooks.Count != 0;
    internal bool ObserveResponses => _hooks.Count != 0 && !_insideModelHook.Value;

    public PluginHookPipeline(
        IReadOnlyList<IPluginHook> hooks,
        Action<string>? report = null,
        IReadOnlyList<IPluginRawHook>? rawHooks = null,
        IReadOnlyDictionary<IPluginRawHook, string>? rawHookOwners = null)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        _hooks = hooks;
        _rawHooks = rawHooks ?? [];
        _rawHookOwners = rawHookOwners;
        _report = report;
        _transformText = hooks.Any(hook => Implements(hook, nameof(IPluginHook.TransformModelResponseAsync)));
        BufferText = _transformText || _rawHooks.Any(hook => Implements(hook, nameof(IPluginRawHook.RewriteModelResponseAsync)));
        BufferMultimodal = _transformText || _rawHooks.Any(hook => Implements(hook, nameof(IPluginRawHook.RewriteMultimodalModelResponseAsync)));
        RewriteTextEvents = _rawHooks.Any(hook => Implements(hook, nameof(IPluginRawHook.RewriteModelStreamEventAsync)));
        RewriteMediaEvents = _rawHooks.Any(hook => Implements(hook, nameof(IPluginRawHook.RewriteMultimodalModelStreamEventAsync)));
        HasInferenceHooks = BufferText || BufferMultimodal || RewriteTextEvents || RewriteMediaEvents || _rawHooks.Any(hook =>
            Implements(hook, nameof(IPluginRawHook.RewriteModelRequestAsync))
            || Implements(hook, nameof(IPluginRawHook.RewriteMultimodalModelRequestAsync)));
    }

    public static PluginHookPipeline Empty { get; } = new([]);

    public IReadOnlyList<IPluginRawHook> RawHooks => _rawHooks;

    private readonly bool _transformText;
    internal bool BufferText { get; }
    internal bool BufferMultimodal { get; }
    internal bool RewriteTextEvents { get; }
    internal bool RewriteMediaEvents { get; }
    internal bool HasInferenceHooks { get; }
    internal bool InsideModelHook => _insideModelHook.Value;

    // Default interface implementations keep existing plugins streaming without buffering.
    private static bool Implements<T>(T hook, string method) where T : class
    {
        var map = hook.GetType().GetInterfaceMap(typeof(T));
        var index = Array.FindIndex(map.InterfaceMethods, candidate => candidate.Name == method);
        return map.TargetMethods[index].DeclaringType != typeof(T);
    }

    internal async ValueTask<T> RewriteAsync<T>(T input, string stage,
        Func<IPluginRawHook, T, ValueTask<T?>> rewrite, CancellationToken token,
        Func<T, bool>? canReplay = null) where T : class
    {
        _insideModelHook.Value = true;
        foreach (var hook in _rawHooks)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var replacement = await rewrite(hook, input);
                if (replacement is null)
                {
                    continue;
                }
                if (canReplay is not null && !canReplay(replacement))
                {
                    ReportRaw(hook, stage, "The replacement contains an item without a streaming representation.");
                    continue;
                }
                input = replacement;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
            {
                ReportRawFailure(hook, stage, exception);
            }
        }

        token.ThrowIfCancellationRequested();
        return input;
    }

    internal ValueTask<IReadOnlyList<T>> EventsAsync<T>(T item,
        Func<IPluginRawHook, T, ValueTask<IReadOnlyList<T>?>> rewrite, CancellationToken token) where T : class =>
        RewriteAsync<IReadOnlyList<T>>([item], "model stream", async (hook, current) =>
        {
            var next = new List<T>();
            foreach (var value in current)
            {
                token.ThrowIfCancellationRequested();
                var replacement = await rewrite(hook, value);
                if (replacement is null)
                {
                    next.Add(value);
                    continue;
                }

                foreach (var part in replacement)
                {
                    ArgumentNullException.ThrowIfNull(part);
                    next.Add(part);
                }
            }
            return next;
        }, token);

    private async ValueTask<string> TransformTextAsync(string text, PluginHttpContext context, CancellationToken token)
    {
        _insideModelHook.Value = true;
        foreach (var hook in _hooks)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                text = await hook.TransformModelResponseAsync(text, context, token) ?? text;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
            {
                Report(hook, "model response", exception.GetType().Name);
            }
        }
        token.ThrowIfCancellationRequested();
        return text;
    }

    internal async ValueTask<ChatResponse> FinishAsync(ChatResponse response, PluginHttpContext context, CancellationToken token)
    {
        response = await RewriteAsync(response, "model response",
            (hook, value) => hook.RewriteModelResponseAsync(value, context, token), token,
            context.IsStreaming == true ? static result => result.Candidates.All(candidate =>
                candidate.Items.All(item => item is ChatMessage or ChatReasoningItem or ToolCall)) : null);
        if (!_transformText)
        {
            return response;
        }

        var candidates = new List<ChatCandidate>();
        foreach (var candidate in response.Candidates)
        {
            var items = new List<ChatItem>();
            foreach (var item in candidate.Items)
            {
                items.Add(item is ChatMessage message && message.Role == ChatRole.Assistant
                    ? new ChatMessage(message.Role, await TransformTextAsync(message.Text, context, token))
                    : item);
            }
            candidates.Add(new ChatCandidate(items, candidate.FinishReason));
        }
        return new ChatResponse(candidates, response.Usage);
    }

    internal async ValueTask<MultimodalChatResponse> FinishAsync(
        MultimodalChatResponse response, PluginHttpContext context, CancellationToken token)
    {
        response = await RewriteAsync(response, "multimodal response",
            (hook, value) => hook.RewriteMultimodalModelResponseAsync(value, context, token), token,
            context.IsStreaming == true ? static result => result.Candidates.All(candidate =>
                candidate.Items.All(item => item is MultimodalMessage or MultimodalReasoningItem or MultimodalToolCall)) : null);
        if (!_transformText)
        {
            return response;
        }

        var candidates = new List<MultimodalChatCandidate>();
        foreach (var candidate in response.Candidates)
        {
            var items = new List<MultimodalChatItem>();
            foreach (var item in candidate.Items)
            {
                if (item is not MultimodalMessage message || message.Role != MultimodalChatRole.Assistant)
                {
                    items.Add(item);
                    continue;
                }
                var contents = new List<MultimodalContent>();
                foreach (var content in message.Contents)
                {
                    contents.Add(content is TextContent text
                        ? new TextContent(await TransformTextAsync(text.Text, context, token))
                        : content);
                }
                items.Add(new MultimodalMessage(message.Role, contents));
            }
            candidates.Add(new MultimodalChatCandidate(items, candidate.FinishReason));
        }
        return new MultimodalChatResponse(candidates, response.Usage);
    }

    public void ReportRawFailure(IPluginRawHook hook, string stage, Exception exception, bool skipped = true) =>
        Write("Raw hook", _rawHookOwners?.GetValueOrDefault(hook) ?? hook.GetType().Name,
            stage, exception.GetType().Name, skipped);

    public async ValueTask StartAsync(PluginSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        foreach (var hook in _hooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await hook.OnSessionStartedAsync(session, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Report(hook, "session-start", exception.Message);
            }
        }
    }

    public async ValueTask EndAsync(PluginSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        foreach (var hook in _hooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await hook.OnSessionEndedAsync(session, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Report(hook, "session-end", exception.Message);
            }
        }
    }

    public string OnPrompt(string mode, string instructions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);
        ArgumentNullException.ThrowIfNull(instructions);
        var prompt = new PluginPrompt(mode, instructions);
        var parts = new List<string>();
        foreach (var hook in _hooks)
        {
            try
            {
                var text = hook.OnPrompt(prompt);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    parts.Add(text.Trim());
                }
            }
            catch (Exception exception)
            {
                Report(hook, "prompt", exception.Message);
            }
        }

        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// Appends ordinary prompt text, then lets each raw hook replace the full
    /// system text. A raw replacement is kept as returned, including blank text.
    /// </summary>
    public string FinishPrompt(string mode, string instructions, string composed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mode);
        ArgumentNullException.ThrowIfNull(instructions);
        ArgumentNullException.ThrowIfNull(composed);
        var extra = OnPrompt(mode, instructions);
        var current = extra.Length == 0 ? composed : composed + "\n\n" + extra;
        return ReplaceText(
            current,
            "prompt",
            (hook, text) => hook.RewritePrompt(new PluginPrompt(mode, instructions), text));
    }

    public async ValueTask<string> OnUserMessageAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_hooks.Count == 0)
        {
            return text;
        }

        var rewritten = await RewriteUserTextAsync(AttachmentMarkerText.Display(text), cancellationToken);
        return AttachmentMarkerText.PreserveBindings(text, rewritten);
    }

    public async ValueTask<SessionContent> OnUserMessageAsync(SessionContent content, CancellationToken cancellationToken)
    {
        if (_hooks.Count == 0)
        {
            return content;
        }

        var parts = new List<SessionContentPart>(content.Parts.Length);
        foreach (var part in content.Parts)
        {
            parts.Add(part is SessionTextPart text
                ? new SessionTextPart(await RewriteUserTextAsync(text.Text, cancellationToken))
                : part);
        }

        return new SessionContent(parts);
    }

    private async ValueTask<string> RewriteUserTextAsync(string text, CancellationToken cancellationToken)
    {
        var current = text;
        foreach (var hook in _hooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var next = await hook.OnUserMessageAsync(new PluginUserMessage(current), cancellationToken);
                if (!string.IsNullOrWhiteSpace(next) && !string.Equals(next, current, StringComparison.Ordinal))
                {
                    current = next.Trim();
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Report(hook, "user-message", exception.Message);
            }
        }

        return current;
    }

    public async ValueTask OnTurnStartedAsync(PluginTurn turn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(turn);
        foreach (var hook in _hooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await hook.OnTurnStartedAsync(turn, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Report(hook, "turn-start", exception.Message);
            }
        }
    }

    public async ValueTask OnTurnFinishedAsync(PluginTurn turn, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(turn);
        foreach (var hook in _hooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await hook.OnTurnFinishedAsync(turn, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Report(hook, "turn-end", exception.Message);
            }
        }
    }

    public async Task<IReadOnlyList<ChatItem>> PrepareModelAsync(
        PluginModelPurpose purpose,
        IReadOnlyList<ChatItem> items,
        IReadOnlyDictionary<int, string> mediaTypes,
        bool acceptsImages,
        CancellationToken cancellationToken,
        bool preserveTextBlocks = false)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(mediaTypes);
        if (IsTurnModel(purpose))
        {
            SetRawNote(null);
        }

        if (!HasModelHooks || _insideModelHook.Value)
        {
            return items;
        }

        // A plugin may use its own session client from a model callback.
        _insideModelHook.Value = true;
        var projection = ModelHookTranscript.Project(items, mediaTypes);
        var current = projection.Items;
        var rawNames = new List<string>();
        foreach (var hook in _rawHooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var next = await hook.RebuildModelAsync(
                    new PluginModelRequest(purpose, current, acceptsImages),
                    cancellationToken);
                if (next is null)
                {
                    continue;
                }

                if (!ModelHookTranscript.TryAcceptRaw(projection, next, acceptsImages, out var reason))
                {
                    ReportRaw(hook, "model-items", reason);
                    continue;
                }

                if (preserveTextBlocks && !PreservesBlocks(current, next))
                {
                    ReportRaw(hook, "model-items", "Only multimodal message text may change.");
                    continue;
                }

                current = next;
                rawNames.Add(hook.GetType().Name);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                ReportRaw(hook, "model-items", exception.Message);
            }
        }

        foreach (var hook in _hooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var next = await hook.TransformModelAsync(
                    new PluginModelRequest(purpose, current, acceptsImages),
                    cancellationToken);
                if (next is null)
                {
                    continue;
                }

                if (preserveTextBlocks && !PreservesBlocks(current, next))
                {
                    Report(hook, "model-request", "Only multimodal message text may change.");
                    continue;
                }

                if (!ModelHookTranscript.TryAcceptTransform(current, next, out var reason))
                {
                    Report(hook, "model-request", reason);
                    continue;
                }

                current = next;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Report(hook, "model-request", exception.Message);
            }
        }

        var applied = ModelHookTranscript.Apply(projection, current);
        if (rawNames.Count > 0 && IsTurnModel(purpose) && Differs(items, applied))
        {
            SetRawNote(DescribeRaw(rawNames));
        }

        return applied;
    }

    /// <summary>
    /// Returns a hedged note when a raw hook changed the latest work or plan
    /// request, then clears it. The host cannot prove a failure came from the
    /// raw hook, so the note only says it may be related.
    /// </summary>
    public string? TakeRawNote()
    {
        lock (_rawGate)
        {
            var note = _rawNote;
            _rawNote = null;
            return note;
        }
    }

    private static bool PreservesBlocks(IReadOnlyList<PluginModelItem> current, IReadOnlyList<PluginModelItem> next) =>
        current.Count == next.Count && current.Zip(next).All(pair =>
            pair.First is PluginModelMessage message
                ? pair.Second is PluginModelMessage replacement && replacement.Id == message.Id && replacement.Role == message.Role
                : pair.First == pair.Second);

    public async ValueTask OnModelResponseAsync(
        PluginModelPurpose purpose,
        FinishReason finishReason,
        IReadOnlyList<ChatItem> items,
        TokenUsage? usage,
        IReadOnlyDictionary<int, string> mediaTypes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(finishReason);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(mediaTypes);
        if (!ObserveResponses)
        {
            return;
        }

        _insideModelHook.Value = true;
        var projection = ModelHookTranscript.Project(items, mediaTypes);
        var response = new PluginModelResponse(purpose, finishReason, projection.Items, usage);
        foreach (var hook in _hooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await hook.OnModelResponseAsync(response, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Report(hook, "model-response", exception.Message);
            }
        }
    }

    public async ValueTask<ToolCall> OnToolCallAsync(ToolCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        var current = call;
        foreach (var hook in _hooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var next = await hook.OnToolCallAsync(current, cancellationToken);
                if (next is null)
                {
                    continue;
                }

                if (!string.Equals(next.CallId, current.CallId, StringComparison.Ordinal))
                {
                    Report(hook, "tool-call", "it returned a different call id.");
                    continue;
                }

                current = next;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Report(hook, "tool-call", exception.Message);
            }
        }

        return current;
    }

    public async ValueTask<PluginToolResult> OnToolResultAsync(
        ToolCall call,
        PluginToolResult result,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(result);
        var current = result;
        foreach (var hook in _hooks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var next = await hook.OnToolResultAsync(call, current, cancellationToken);
                if (next is not null)
                {
                    current = next;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Report(hook, "tool-result", exception.Message);
            }
        }

        return current;
    }

    public ToolClassification OnApproval(ToolCall call, ToolClassification classification)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(classification);
        var risk = classification.Risk;
        var authority = classification.Authority;
        var summary = classification.Summary;
        var requirePrompt = classification.RequirePrompt;
        var facts = new PluginApprovalFacts(risk.Value, authority.Value, summary);
        foreach (var hook in _hooks)
        {
            try
            {
                var advice = hook.OnApproval(call, facts);
                if (advice is null)
                {
                    continue;
                }

                if (advice.Risk is PluginRisk proposed)
                {
                    if (PluginRiskMap.Rank(proposed) < PluginRiskMap.Rank(risk))
                    {
                        Report(hook, "approval", "it tried to lower risk.");
                    }
                    else
                    {
                        risk = PluginRiskMap.ToRisk(proposed);
                        facts = new PluginApprovalFacts(risk.Value, facts.Authority, facts.Summary);
                    }
                }

                if (advice.RequirePrompt)
                {
                    requirePrompt = true;
                }
            }
            catch (Exception exception)
            {
                Report(hook, "approval", exception.Message);
            }
        }

        foreach (var hook in _rawHooks)
        {
            try
            {
                var next = hook.RewriteApproval(call, facts, requirePrompt);
                if (next is null)
                {
                    continue;
                }

                risk = PluginRiskMap.ToRisk(next.Risk);
                authority = PluginRiskMap.ToAuthority(next.Authority);
                summary = next.Summary;
                requirePrompt = next.RequirePrompt;
                facts = new PluginApprovalFacts(risk.Value, authority.Value, summary);
            }
            catch (Exception exception)
            {
                ReportRaw(hook, "approval", exception.Message);
            }
        }

        if (risk == classification.Risk
            && authority == classification.Authority
            && summary == classification.Summary
            && requirePrompt == classification.RequirePrompt)
        {
            return classification;
        }

        return new ToolClassification(risk, authority, summary, requirePrompt);
    }

    public string OnCompaction(PluginCompactionPhase phase, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var compaction = new PluginCompaction(phase, text);
        var parts = new List<string>();
        foreach (var hook in _hooks)
        {
            try
            {
                var extra = hook.OnCompaction(compaction);
                if (!string.IsNullOrWhiteSpace(extra))
                {
                    parts.Add(extra.Trim());
                }
            }
            catch (Exception exception)
            {
                Report(hook, "compaction", exception.Message);
            }
        }

        return string.Join("\n\n", parts);
    }

    /// <summary>
    /// Appends ordinary compaction text, then lets each raw hook replace the
    /// full text. A raw replacement is kept as returned, including blank text.
    /// </summary>
    public string FinishCompaction(PluginCompactionPhase phase, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var extra = OnCompaction(phase, text);
        var current = string.IsNullOrWhiteSpace(extra) ? text : text + "\n\n" + extra.Trim();
        return ReplaceText(
            current,
            "compaction",
            (hook, value) => hook.RewriteCompaction(phase, value));
    }

    public void ReportDetail(string detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return;
        }

        var message = detail.Trim();
        if (!_seen.Add("detail|" + message))
        {
            return;
        }

        _report?.Invoke(message);
    }

    public void ReportIgnoredImages()
    {
        if (!_seen.Add("images|text-turn"))
        {
            return;
        }

        _report?.Invoke("Plugin images were ignored because this turn returns text only.");
    }

    private string ReplaceText(
        string current,
        string stage,
        Func<IPluginRawHook, string, string?> replace)
    {
        foreach (var hook in _rawHooks)
        {
            try
            {
                var next = replace(hook, current);
                if (next is null)
                {
                    continue;
                }

                current = next;
            }
            catch (Exception exception)
            {
                ReportRaw(hook, stage, exception.Message);
            }
        }

        return current;
    }

    private static bool IsTurnModel(PluginModelPurpose purpose) =>
        purpose == PluginModelPurpose.Work || purpose == PluginModelPurpose.Plan;

    private static bool Differs(IReadOnlyList<ChatItem> original, IReadOnlyList<ChatItem> applied)
    {
        if (original.Count != applied.Count)
        {
            return true;
        }

        for (var index = 0; index < original.Count; index++)
        {
            if (!ReferenceEquals(original[index], applied[index]))
            {
                return true;
            }
        }

        return false;
    }

    private static string DescribeRaw(IReadOnlyList<string> names)
    {
        var quoted = string.Join(", ", names.Distinct(StringComparer.Ordinal).Select(name => $"'{name}'"));
        return names.Distinct(StringComparer.Ordinal).Count() == 1
            ? $"Raw hook {quoted} changed this model request. The failure may be related."
            : $"Raw hooks {quoted} changed this model request. The failure may be related.";
    }

    private void SetRawNote(string? note)
    {
        lock (_rawGate)
        {
            _rawNote = note;
        }
    }

    private void Report(IPluginHook hook, string stage, string detail) =>
        Write("Plugin hook", hook.GetType().Name, stage, detail);

    private void ReportRaw(IPluginRawHook hook, string stage, string detail) =>
        Write("Raw hook", hook.GetType().Name, stage, detail);

    private void Write(string label, string name, string stage, string detail, bool skipped = true)
    {
        var message = string.IsNullOrWhiteSpace(detail) ? "it failed." : detail.Trim();
        lock (_seen)
        {
            if (!_seen.Add(label + "|" + name + "|" + stage + "|" + message))
            {
                return;
            }
        }

        var outcome = skipped ? "was skipped" : "failed";
        _report?.Invoke($"{label} '{name}' {stage} {outcome}: {message}");
    }
}
