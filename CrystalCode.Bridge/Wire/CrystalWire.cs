using System.Globalization;
using System.Text.Json;

using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Bridge.Transport;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Catalogs;
using CrystalCode.Engine.Sessions.Children;
using CrystalCode.Engine.Sessions.Pursue;
using CrystalCode.Engine.Sessions.Transcripts;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Todos;

namespace CrystalCode.Bridge.Wire;

/// <summary>
/// Plain Crystal values for <c>_crystal/*</c> results and notifications,
/// written field by field with the same names as <c>crystal server</c> uses,
/// so a client that knows one surface reads the other. Opaque reasoning
/// state, image bytes, system prompts, and settings objects are never written.
/// </summary>
internal static class CrystalWire
{
    public static void Usage(Utf8JsonWriter writer, string name, TokenUsage? usage)
    {
        if (usage is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteNumber("inputTokens", usage.InputTokenCount);
        writer.WriteNumber("outputTokens", usage.OutputTokenCount);
        if (usage.ReasoningTokenCount is { } reasoning)
        {
            writer.WriteNumber("reasoningTokens", reasoning);
        }

        writer.WriteNumber("totalTokens", usage.TotalTokenCount);
        writer.WriteEndObject();
    }

    public static void Chrome(Utf8JsonWriter writer, string name, SessionChrome? chrome)
    {
        if (chrome is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteString("provider", chrome.Provider);
        writer.WriteString("sessionId", chrome.SessionId);
        writer.WriteString("model", chrome.Model);
        writer.WriteString("workspace", chrome.WorkspaceRoot);
        writer.WriteString("mode", chrome.Mode ?? (chrome.PlanMode ? "plan" : "work"));
        writer.WriteBoolean("planMode", chrome.PlanMode);
        writer.WriteString("approval", chrome.Approval.Value);
        writer.WriteString("thinking", chrome.Thinking);
        writer.WriteString("promptSet", chrome.PromptSet);
        writer.WriteNumber("contextWindow", chrome.ContextWindow);
        writer.WriteString("serviceTier", chrome.ServiceTier);
        writer.WriteString("speed", chrome.Speed);
        writer.WriteBoolean("agentsEnabled", chrome.AgentsEnabled);
        Pending(writer, "pending", chrome.Pending);
        Reviewer(writer, "reviewer", chrome.Reviewer);
        ExtendedApproval(writer, "extendedApproval", chrome.ExtendedApproval);
        SideModel(writer, "compaction", chrome.Compaction);
        SideModel(writer, "image", chrome.Image);
        SideModel(writer, "audio", chrome.Audio);
        SideModel(writer, "video", chrome.Video);
        SideModel(writer, "document", chrome.Document);
        writer.WriteString("topic", chrome.Topic);
        if (chrome.TokenEstimator is { } estimator)
        {
            writer.WriteString("tokenEstimator", estimator);
            writer.WriteBoolean("tokenEstimatorFallback", chrome.TokenEstimatorFallback);
        }
        if (chrome.TokenEstimatorFallbackFrom is { } fallback)
        {
            writer.WriteString("tokenEstimatorFallbackFrom", fallback);
        }
        if (chrome.TokenEstimatorNextLaunch is { } nextLaunch)
        {
            writer.WriteString("tokenEstimatorNextLaunch", nextLaunch);
        }
        if (chrome.CompactionLimit > 0)
        {
            writer.WriteNumber("compactionLimit", chrome.CompactionLimit);
        }
        writer.WriteStartObject("metrics");
        var metrics = chrome.Metrics;
        if (metrics.FirstTokenTicks is { } firstTokenTicks)
        {
            writer.WriteNumber("firstTokenTicks", firstTokenTicks);
        }
        if (metrics.RequestTicks is { } requestTicks)
        {
            writer.WriteNumber("requestTicks", requestTicks);
        }
        if (metrics.OutputTokens is { } outputTokens)
        {
            writer.WriteNumber("outputTokens", outputTokens);
        }
        writer.WriteNumber("timedOutputTokens", metrics.TimedOutputTokens);
        writer.WriteNumber("timedRequestTicks", metrics.TimedRequestTicks);
        writer.WriteNumber("retries", metrics.Retries);
        writer.WriteNumber("compactions", metrics.Compactions);
        if (metrics.LastCompactionUtc is { } lastCompactionUtc)
        {
            writer.WriteString("lastCompactionUtc", lastCompactionUtc);
        }
        if (metrics.LastCompactionTicks is { } lastCompactionTicks)
        {
            writer.WriteNumber("lastCompactionTicks", lastCompactionTicks);
        }
        writer.WriteNumber("succeeded", metrics.Succeeded);
        writer.WriteNumber("failed", metrics.Failed);
        writer.WriteNumber("rejected", metrics.Rejected);
        writer.WriteEndObject();
        writer.WriteString("startedUtc", chrome.StartedUtc);
        if (chrome.ReportedReasoningTokens is { } reasoning)
        {
            writer.WriteNumber("reportedReasoningTokens", reasoning);
        }
        writer.WriteNumber("userTurns", chrome.UserTurns);
        writer.WriteNumber("modelCalls", chrome.ModelCalls);
        writer.WriteNumber("toolCalls", chrome.ToolCalls);
        writer.WriteBoolean("skillsEnabled", chrome.SkillsEnabled);
        writer.WriteBoolean("externalToolsEnabled", chrome.ExternalToolsEnabled);
        writer.WriteNumber("planTools", chrome.PlanTools);
        writer.WriteNumber("workTools", chrome.WorkTools);
        writer.WriteNumber("externalTools", chrome.ExternalTools);
        writer.WriteBoolean("pluginsEnabled", chrome.PluginsEnabled);
        writer.WriteNumber("plugins", chrome.Plugins);
        writer.WriteBoolean("globalRulesEnabled", chrome.GlobalRulesEnabled);
        writer.WriteBoolean("projectRulesEnabled", chrome.ProjectRulesEnabled);
        writer.WriteBoolean("mcpEnabled", chrome.McpEnabled);
        writer.WriteNumber("mcpServers", chrome.McpServers);
        writer.WriteNumber("mcpTools", chrome.McpTools);
        writer.WriteEndObject();
    }

    private static void SideModel(Utf8JsonWriter writer, string name, SideModelChrome? model)
    {
        if (model is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteString("provider", model.Provider);
        writer.WriteString("model", model.Model);
        writer.WriteString("thinking", model.Thinking);
        writer.WriteString("serviceTier", model.ServiceTier);
        writer.WriteString("speed", model.Speed);
        writer.WriteString("context", model.Context);
        writer.WriteEndObject();
    }

    private static void Reviewer(Utf8JsonWriter writer, string name, ReviewerChrome? reviewer)
    {
        if (reviewer is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        ReviewerFields(writer, reviewer);
        writer.WriteEndObject();
    }

    private static void ReviewerFields(Utf8JsonWriter writer, ReviewerChrome reviewer)
    {
        writer.WriteString("provider", reviewer.Provider);
        writer.WriteString("model", reviewer.Model);
        writer.WriteString("thinking", reviewer.Thinking);
        writer.WriteString("serviceTier", reviewer.ServiceTier);
        writer.WriteString("speed", reviewer.Speed);
        writer.WriteString("context", reviewer.Context);
    }

    private static void ExtendedApproval(Utf8JsonWriter writer, string name, ExtendedApprovalChrome? extended)
    {
        if (extended is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        ReviewerFields(writer, extended.Reviewer);
        writer.WriteString("trigger", extended.Trigger);
        writer.WriteBoolean("includePrimaryReview", extended.IncludePrimaryReview);
        writer.WriteEndObject();
    }

    internal static void TurnBudget(Utf8JsonWriter writer, string name, (int Used, int Limit)? budget)
    {
        if (budget is { } value)
        {
            writer.WriteStartObject(name);
            writer.WriteNumber("used", value.Used);
            writer.WriteNumber("limit", value.Limit);
            writer.WriteEndObject();
        }
    }

    /// <summary>
    /// Settings chosen during a turn that apply on the next turn. The object
    /// is always present; a key appears only for a setting that waits. A
    /// pending tier or speed of <c>unset</c> clears that slot.
    /// </summary>
    public static void Pending(Utf8JsonWriter writer, string name, SessionPendingSettings? pending)
    {
        writer.WriteStartObject(name);
        if (pending is not null)
        {
            if (pending.Provider is { } provider && pending.Model is { } model)
            {
                writer.WriteString("provider", provider);
                writer.WriteString("model", model);
            }

            if (pending.ContextWindow is int window)
            {
                writer.WriteNumber("contextWindow", window);
            }

            PendingValue(writer, "serviceTier", pending.ServiceTier);
            PendingValue(writer, "speed", pending.Speed);
            PendingValue(writer, "thinking", pending.Thinking);
            PendingValue(writer, "mode", pending.Mode);
            PendingValue(writer, "approval", pending.Approval);
            PendingValue(writer, "approvalThinking", pending.ApprovalThinking);
            PendingValue(writer, "extendedApprovalThinking", pending.ExtendedApprovalThinking);
            PendingValue(writer, "extendedApprovalTrigger", pending.ExtendedApprovalTrigger);
            if (pending.WebTools is { } web)
            {
                writer.WriteStartObject("webTools");
                writer.WriteBoolean("enabled", web.Enabled);
                if (web.Provider is { } webProvider)
                {
                    writer.WriteString("provider", webProvider);
                }

                writer.WriteBoolean("fallback", web.Fallback);
                writer.WriteStartArray("fallbackOrder");
                foreach (var fallbackName in web.FallbackOrder)
                {
                    writer.WriteStringValue(fallbackName);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            if (pending.ExtendedApprovalPrimary is bool primary)
            {
                writer.WriteBoolean("extendedApprovalPrimary", primary);
            }
        }

        writer.WriteEndObject();
    }

    private static void PendingValue(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }

    public static void Preferences(Utf8JsonWriter writer, string name, SessionPreferences? preferences)
    {
        if (preferences is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteBoolean("estimatedTokens", preferences.EstimatedTokens);
        writer.WriteBoolean("todoBar", preferences.TodoBar);
        writer.WriteNumber("todoBarRows", preferences.TodoBarRows);
        writer.WriteBoolean("verboseTools", preferences.VerboseTools);
        writer.WriteBoolean("verboseCommands", preferences.VerboseCommands);
        writer.WriteBoolean("verboseResults", preferences.VerboseResults);
        writer.WriteBoolean("verboseCalls", preferences.VerboseCalls);
        writer.WriteBoolean("verboseApprovals", preferences.VerboseApprovals);
        writer.WriteBoolean("verboseReview", preferences.VerboseReview);
        writer.WriteBoolean("verboseThinking", preferences.VerboseThinking);
        writer.WriteBoolean("statusLineEnabled", preferences.StatusLineEnabled);
        Strings(writer, "statusLineFields", preferences.StatusLineFields);
        writer.WriteStartArray("statusLineRules");
        foreach (var rule in preferences.StatusLineRules)
        {
            writer.WriteStartObject();
            writer.WriteString("field", rule.Field);
            writer.WriteBoolean("keep", rule.Keep);
            if (rule.HideBelow is { } hideBelow)
            {
                writer.WriteNumber("hideBelow", hideBelow);
            }
            else
            {
                writer.WriteNull("hideBelow");
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        Strings(writer, "statusLineDrop", preferences.StatusLineDrop);
        writer.WriteBoolean("statusLineTitleCase", preferences.StatusLineTitleCase);
        writer.WriteString("theme", preferences.Theme);
        writer.WriteBoolean("approvalColors", preferences.ApprovalColors);
        writer.WriteEndObject();
    }

    public static void StatusFields(Utf8JsonWriter writer, string name, IReadOnlyList<StatusFieldValue> fields)
    {
        writer.WriteStartArray(name);
        foreach (var field in fields)
        {
            writer.WriteStartObject();
            writer.WriteString("name", field.Name);
            writer.WriteString("text", field.Text);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    public static void Strings(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }

    /// <summary>The full completion tree, for a client that wants nested completion.</summary>
    public static void Commands(Utf8JsonWriter writer, string name, IReadOnlyList<SlashCompletion> commands)
    {
        writer.WriteStartArray(name);
        foreach (var command in commands)
        {
            writer.WriteStartObject();
            writer.WriteString("name", command.Name);
            writer.WriteString("help", command.Help);
            Strings(writer, "keys", command.Keys);
            writer.WriteBoolean("argumentsOptional", command.ArgumentsOptional);
            if (command.ArgumentOptions.Count > 0)
            {
                Commands(writer, "arguments", command.ArgumentOptions);
            }

            if (command.TrailingArgumentOptions.Count > 0)
            {
                Commands(writer, "argumentsAfterValue", command.TrailingArgumentOptions);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    public static void Todos(Utf8JsonWriter writer, string name, IEnumerable<TodoItem> todos)
    {
        writer.WriteStartArray(name);
        foreach (var todo in todos)
        {
            writer.WriteStartObject();
            writer.WriteString("id", todo.Id);
            writer.WriteString("content", todo.Content);
            writer.WriteString("status", TodoList.StatusName(todo.Status));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    public static void Document(Utf8JsonWriter writer, string name, TranscriptDocument document)
    {
        writer.WriteStartObject(name);
        writer.WriteString("title", document.Title);
        writer.WriteStartArray("blocks");
        foreach (var block in document.Blocks)
        {
            writer.WriteStartObject();
            writer.WriteString("type", block.Kind);
            writer.WriteStartArray("columns");
            foreach (var column in block.Columns)
            {
                writer.WriteStringValue(column);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("rows");
            foreach (var row in block.Rows)
            {
                writer.WriteStartArray();
                foreach (var cell in row)
                {
                    writer.WriteStringValue(cell);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("lines");
            foreach (var line in block.Lines)
            {
                writer.WriteStringValue(line);
            }

            writer.WriteEndArray();
            writer.WriteNumber("omitted", block.Omitted);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static void Items(Utf8JsonWriter writer, string name, IEnumerable<ChatItem> items)
    {
        writer.WriteStartArray(name);
        foreach (var item in items)
        {
            writer.WriteStartObject();
            switch (item)
            {
                case ChatMessage message:
                    writer.WriteString("kind", "message");
                    writer.WriteString("role", message.Role.Value);
                    MessageContent(writer, SessionContent.FromMessage(message));
                    break;
                case ChatReasoningItem reasoning:
                    writer.WriteString("kind", "reasoning");
                    writer.WriteStartArray("segments");
                    foreach (var segment in reasoning.Content.TextSegments)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("kind", segment.Kind.Value);
                        writer.WriteString("text", segment.Text);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteBoolean("hasState", reasoning.Content.State is not null);
                    break;
                case ToolCall call:
                    writer.WriteString("kind", "tool_call");
                    Call(writer, call);
                    break;
                case ToolResult result:
                    writer.WriteString("kind", "tool_result");
                    writer.WriteString("callId", result.CallId);
                    writer.WriteString("status", result.Status.Value);
                    MessageContent(writer, SessionContent.FromToolResult(result));
                    break;
                default:
                    writer.WriteString("kind", "unknown");
                    break;
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    public static void Call(Utf8JsonWriter writer, ToolCall call)
    {
        writer.WriteString("callId", call.CallId);
        writer.WriteString("name", call.Name);
        writer.WriteString("arguments", call.Arguments);
        writer.WriteString("inputKind", call.InputKind.Value);
    }

    public static void MessageContent(Utf8JsonWriter writer, SessionContent content, bool draft = false)
    {
        writer.WriteString("text", content.Text);
        writer.WriteStartArray("content");
        foreach (var part in content.Parts)
        {
            writer.WriteStartObject();
            switch (part)
            {
                case SessionTextPart text:
                    writer.WriteString("type", "text");
                    writer.WriteString("text", text.Text);
                    break;
                case SessionAttachmentPart attachment:
                    writer.WriteString("type", "attachment");
                    AttachmentReference(writer, attachment, draft);
                    break;
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    public static void Queue(Utf8JsonWriter writer, string name, IEnumerable<SessionContent> items)
    {
        writer.WriteStartArray(name);
        foreach (var item in items)
        {
            writer.WriteStartObject();
            MessageContent(writer, item);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    public static void AttachmentReference(Utf8JsonWriter writer, SessionAttachmentPart attachment, bool draft)
    {
        var kind = ResourceKinds.Word(attachment.Kind);
        writer.WriteString("kind", kind);
        writer.WriteNumber("number", attachment.Number);
        if (draft)
        {
            writer.WriteString("uri", $"crystal-resource://draft/{kind}/{attachment.Number.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    public static SessionAttachmentPart? DraftReference(string uri)
    {
        const string prefix = "crystal-resource://draft/";
        if (!uri.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var path = uri.AsSpan(prefix.Length);
        var separator = path.IndexOf('/');
        return separator > 0 && ResourceKinds.TryParse(path[..separator].ToString(), out var kind)
            && int.TryParse(path[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number > 0 ? new SessionAttachmentPart(kind, number) : null;
    }

    public static SessionContent ReadContent(JsonElement parameters)
    {
        var content = JsonParams.OptionalArray(parameters, "content")
            ?? throw JsonRpcException.InvalidParams("content must be an array of message parts.");
        var parts = new List<SessionContentPart>();
        foreach (var part in content.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object)
            {
                throw JsonRpcException.InvalidParams("Each content part must be an object.");
            }

            parts.Add(JsonParams.RequiredString(part, "type") switch
            {
                "text" => new SessionTextPart(JsonParams.RequiredString(part, "text")),
                "attachment" => ReadAttachmentReference(part),
                _ => throw JsonRpcException.InvalidParams("type must be text or attachment.")
            });
        }

        return new SessionContent(parts);
    }

    public static ResourceKind ReadResourceKind(JsonElement value) =>
        ResourceKinds.TryParse(JsonParams.RequiredString(value, "kind"), out var kind)
            ? kind
            : throw JsonRpcException.InvalidParams("kind must be image, audio, video, or document.");

    public static SessionAttachmentPart ReadAttachmentReference(JsonElement value)
    {
        var kind = ReadResourceKind(value);
        if (!value.TryGetProperty("number", out var number) || number.ValueKind != JsonValueKind.Number
            || !number.TryGetInt32(out var id) || id <= 0)
        {
            throw JsonRpcException.InvalidParams("number must be a positive integer.");
        }

        return new SessionAttachmentPart(kind, id);
    }

    public static void Side(Utf8JsonWriter writer, string name, SideQuestionSnapshot side)
    {
        writer.WriteStartObject(name);
        writer.WriteBoolean("announce", side.Announce);
        writer.WriteBoolean("running", side.Running);
        writer.WriteBoolean("thinking", side.Thinking);
        writer.WriteString("pendingQuestion", side.PendingQuestion);
        writer.WriteString("liveAnswer", side.LiveAnswer);
        Optional(writer, "failure", side.Failure);
        writer.WriteStartArray("exchanges");
        foreach (var exchange in side.Exchanges)
        {
            writer.WriteStartObject();
            writer.WriteString("question", exchange.Question);
            writer.WriteString("answer", exchange.Answer);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>A child without its system prompt, model context, or image bytes. <paramref name="full"/> adds the archive.</summary>
    public static void Child(Utf8JsonWriter writer, ChildSessionDocument child, bool full)
    {
        writer.WriteStartObject();
        writer.WriteString("id", child.Id);
        writer.WriteString("parentCallId", child.ParentCallId);
        writer.WriteString("agent", child.Agent);
        writer.WriteString("label", child.Label);
        writer.WriteString("status", child.Status);
        Optional(writer, "stopReason", child.StopReason);
        writer.WriteStartObject("model");
        Optional(writer, "provider", child.Model.Provider);
        Optional(writer, "model", child.Model.Model);
        Optional(writer, "thinking", child.Model.Thinking);
        if (child.Model.Context is { } context)
        {
            writer.WriteNumber("contextWindow", context);
        }

        Optional(writer, "serviceTier", child.Model.Tier);
        Optional(writer, "speed", child.Model.Speed);
        writer.WriteEndObject();
        Strings(writer, "tools", child.Tools);
        Todos(writer, "todos", ChildSessionFold.Todos(child));
        Usage(writer, "usage", ChildSessionFold.Usage(child.Usage));
        Usage(writer, "cumulativeUsage", ChildSessionFold.Usage(child.CumulativeUsage));
        writer.WriteNumber("modelCalls", child.ModelCalls);
        writer.WriteNumber("toolCalls", child.ToolCalls);
        Strings(writer, "notes", child.Notes);
        if (full)
        {
            Items(writer, "archive", TranscriptCodec.Read(child.Archive));
        }

        writer.WriteEndObject();
    }

    internal static void Access(Utf8JsonWriter writer, AccessListing listing)
    {
        writer.WriteStartObject("access");
        writer.WriteString("scope", listing.Workspace is null ? "default" : "session");
        if (listing.Workspace is { } workspace)
        {
            writer.WritePropertyName("workspace");
            DirectoryRule(writer, workspace);
            writer.WriteString("description", AccessListing.Scope);
        }

        writer.WriteStartArray("rules");
        foreach (var rule in listing.Rules)
        {
            DirectoryRule(writer, rule);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void DirectoryRule(Utf8JsonWriter writer, DirectoryAccess rule)
    {
        writer.WriteStartObject();
        writer.WriteString("path", rule.Path);
        writer.WriteString("mode", rule.Mode);
        writer.WriteEndObject();
    }

    public static void Status(Utf8JsonWriter writer, string name, SessionStatus status)
    {
        writer.WriteStartObject(name);
        writer.WriteString("sessionId", status.SessionId);
        writer.WriteString("startedUtc", status.StartedUtc);
        writer.WriteString("workspace", status.WorkspaceRoot);
        writer.WriteString("mode", status.Mode ?? (status.PlanMode ? "plan" : "work"));
        writer.WriteString("approval", status.Approval.Value);
        writer.WriteString("thinking", status.Thinking);
        writer.WriteString("promptSet", status.PromptSet);
        writer.WriteString("provider", status.Provider);
        writer.WriteString("model", status.Model);
        writer.WriteNumber("contextWindow", status.ContextWindow);
        writer.WriteString("serviceTier", status.ServiceTier);
        writer.WriteString("speed", status.Speed);
        Usage(writer, "usage", status.Usage);
        Usage(writer, "cumulativeUsage", status.CumulativeUsage);
        if (status.CacheUsage is { } sessionCache)
        {
            CacheUsage(writer, "cacheUsage", sessionCache);
        }

        CacheBreakdown(writer, status.CacheBreakdown);

        if (status.RequestUsage is { Count: > 0 } requestUsage)
        {
            writer.WriteStartArray("requestUsage");
            foreach (var usage in requestUsage)
            {
                writer.WriteStartObject();
                writer.WriteString("scope", usage.Scope);
                writer.WriteString("provider", usage.Provider);
                writer.WriteString("model", usage.Model);
                writer.WriteNumber("httpAttempts", usage.HttpAttempts);
                writer.WriteNumber("requestCount", usage.RequestCount);
                writer.WriteNumber("usageReports", usage.UsageReports);
                WriteUsageCount(writer, "inputTokens", usage.InputTokens);
                WriteUsageCount(writer, "outputTokens", usage.OutputTokens);
                WriteUsageCount(writer, "reasoningTokens", usage.ReasoningTokens);
                WriteUsageCount(writer, "cacheReadTokens", usage.CacheReadTokens);
                WriteUsageCount(writer, "cacheWriteTokens", usage.CacheWriteTokens);
                WriteUsageCount(writer, "uncachedInputTokens", usage.UncachedInputTokens);
                writer.WriteStartObject("coverage");
                writer.WriteNumber("inputTokens", usage.Coverage.InputTokens);
                writer.WriteNumber("outputTokens", usage.Coverage.OutputTokens);
                writer.WriteNumber("reasoningTokens", usage.Coverage.ReasoningTokens);
                writer.WriteNumber("cacheReadTokens", usage.Coverage.CacheReadTokens);
                writer.WriteNumber("cacheWriteTokens", usage.Coverage.CacheWriteTokens);
                writer.WriteNumber("uncachedInputTokens", usage.Coverage.UncachedInputTokens);
                writer.WriteEndObject();
                if (usage.CacheWritesByLifetime.Count > 0)
                {
                    writer.WriteStartArray("cacheWritesByLifetime");
                    foreach (var writes in usage.CacheWritesByLifetime)
                    {
                        writer.WriteStartObject();
                        writer.WriteNumber("lifetimeSeconds", writes.LifetimeSeconds);
                        writer.WriteNumber("tokens", writes.Tokens);
                        writer.WriteNumber("reports", writes.Reports);
                        writer.WriteEndObject();
                    }
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        writer.WriteNumber("userTurns", status.UserTurns);
        writer.WriteNumber("modelCalls", status.ModelCalls);
        writer.WriteNumber("toolCalls", status.ToolCalls);
        writer.WriteNumber("queuedMessages", status.QueuedMessages);
        writer.WriteNumber("todos", status.Todos);
        writer.WriteNumber("planTools", status.PlanTools);
        writer.WriteNumber("workTools", status.WorkTools);
        writer.WriteNumber("externalTools", status.ExternalTools);
        writer.WriteNumber("plugins", status.Plugins);
        writer.WriteNumber("mcpServers", status.McpServers);
        writer.WriteNumber("mcpTools", status.McpTools);
        writer.WriteBoolean("skillsEnabled", status.SkillsEnabled);
        writer.WriteBoolean("externalToolsEnabled", status.ExternalToolsEnabled);
        writer.WriteBoolean("pluginsEnabled", status.PluginsEnabled);
        writer.WriteBoolean("mcpEnabled", status.McpEnabled);
        writer.WriteBoolean("globalRulesEnabled", status.GlobalRulesEnabled);
        writer.WriteBoolean("projectRulesEnabled", status.ProjectRulesEnabled);
        writer.WriteBoolean("estimatedTokensEnabled", status.EstimatedTokensEnabled);
        writer.WriteBoolean("customStatusLineEnabled", status.CustomStatusLineEnabled);
        Optional(writer, "approvalModel", status.ApprovalModel);
        Optional(writer, "approvalThinking", status.ApprovalThinking);
        Optional(writer, "extendedApprovalModel", status.ExtendedApprovalModel);
        Optional(writer, "extendedApprovalThinking", status.ExtendedApprovalThinking);
        Optional(writer, "extendedApprovalTrigger", status.ExtendedApprovalTrigger);
        if (status.ExtendedApprovalPrimaryReview is { } primary)
        {
            writer.WriteBoolean("extendedApprovalPrimaryReview", primary);
        }

        Optional(writer, "compactionModel", status.CompactionModel);
        Optional(writer, "microCompaction", status.MicroCompaction);
        Optional(writer, "retry", status.Retry);
        Optional(writer, "approvalRetry", status.ApprovalRetry);
        Pending(writer, "pending", status.Pending);
        writer.WriteEndObject();
    }

    public static void StatsPage(Utf8JsonWriter writer, SessionStatsPage page)
    {
        writer.WriteString("scope", page.Scope);
        Stats(writer, "report", page.Report, page.Scope == "all");
        writer.WriteNumber("offset", page.Offset);
        writer.WriteNumber("limit", page.Limit);
        writer.WriteNumber("total", page.Total);
        writer.WriteStartArray("activities");
        foreach (var row in page.Activities)
        {
            var key = row.Key;
            writer.WriteStartObject();
            writer.WriteString("day", key.Day.ToString("O"));
            writer.WriteString("workspace", key.Workspace);
            writer.WriteString("kind", key.Kind);
            writer.WriteString("scope", key.Scope);
            writer.WriteString("provider", key.Provider);
            writer.WriteString("model", key.Model);
            writer.WriteString("purpose", key.Purpose);
            writer.WriteString("name", key.Name);
            writer.WriteString("outcome", key.Outcome);
            writer.WriteNumber("count", row.Count);
            WriteUsageCount(writer, "inputTokens", row.InputTokens);
            WriteUsageCount(writer, "outputTokens", row.OutputTokens);
            WriteUsageCount(writer, "reasoningTokens", row.ReasoningTokens);
            writer.WriteNumber("inputReports", row.InputReports);
            writer.WriteNumber("outputReports", row.OutputReports);
            writer.WriteNumber("reasoningReports", row.ReasoningReports);
            WriteUsageCount(writer, "httpAttempts", row.HttpAttempts);
            WriteUsageCount(writer, "durationTicks", row.DurationTicks);
            WriteUsageCount(writer, "firstTokenTicks", row.FirstTokenTicks);
            writer.WriteNumber("firstTokenReports", row.FirstTokenReports);
            WriteUsageCount(writer, "beforeTokens", row.BeforeTokens);
            WriteUsageCount(writer, "afterTokens", row.AfterTokens);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    public static void Stats(Utf8JsonWriter writer, string name, SessionStatsReport report, bool allWorkspaces)
    {
        writer.WriteStartObject(name);
        writer.WriteBoolean("allWorkspaces", allWorkspaces);
        writer.WriteNumber("sessions", report.Sessions);
        writer.WriteNumber("userTurns", report.UserTurns);
        writer.WriteNumber("modelCalls", report.ModelCalls);
        writer.WriteNumber("toolCalls", report.ToolCalls);
        WriteUsageCount(writer, "inputTokens", report.InputTokens);
        WriteUsageCount(writer, "outputTokens", report.OutputTokens);
        WriteUsageCount(writer, "reasoningTokens", report.ReasoningTokens);
        WriteUsageCount(writer, "totalTokens", report.TotalTokens);
        WriteUsageCount(writer, "averageTokensPerSession", report.AverageTokensPerSession);
        WriteUsageCount(writer, "medianTokensPerSession", report.MedianTokensPerSession);
        if (report.TokenTrackedSessions is { } tokenSessions)
        {
            writer.WriteNumber("tokenTrackedSessions", tokenSessions);
        }

        if (report.ReasoningTrackedSessions is { } reasoningSessions)
        {
            writer.WriteNumber("reasoningTrackedSessions", reasoningSessions);
        }

        if (report.CacheWindowDays is { } cacheWindow)
        {
            writer.WriteNumber("cacheWindowDays", cacheWindow);
        }

        writer.WriteNumber("cacheTrackedSessions", report.CacheTrackedSessions);
        if (report.CacheUsage is { } cache)
        {
            CacheUsage(writer, "cacheUsage", cache);
        }

        CacheBreakdown(writer, report.CacheBreakdown);

        writer.WriteNumber("windowDays", report.WindowDays);
        Date(writer, "earliest", report.Earliest);
        Date(writer, "latest", report.Latest);
        writer.WriteStartArray("topTools");
        foreach (var tool in report.TopTools)
        {
            writer.WriteStartObject();
            writer.WriteString("name", tool.Name);
            writer.WriteNumber("count", tool.Count);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static void ToolCatalog(Utf8JsonWriter writer, string name, ToolCatalogReport report)
    {
        writer.WriteStartObject(name);
        Definitions(writer, "plan", report.Plan);
        Definitions(writer, "work", report.Work);
        writer.WriteStartArray("external");
        foreach (var tool in report.External)
        {
            writer.WriteStartObject();
            writer.WriteString("name", tool.Name);
            writer.WriteString("set", tool.SetName);
            writer.WriteString("source", tool.Source.Value);
            writer.WriteBoolean("plan", tool.Catalogs.Plan);
            writer.WriteBoolean("work", tool.Catalogs.Work);
            writer.WriteString("declaredApproval", tool.DeclaredApproval.Value);
            writer.WriteString("effectiveApproval", tool.EffectiveApproval.Value);
            writer.WriteBoolean("hasApprovalClassifier", tool.HasApprovalClassifier);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        Strings(writer, "externalNotes", report.ExternalNotes);
        writer.WriteBoolean("externalToolsEnabled", report.ExternalToolsEnabled);
        writer.WriteStartObject("externalApproval");
        writer.WriteString("home", report.ExternalApproval.Home.Value);
        writer.WriteString("project", report.ExternalApproval.Project.Value);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    public static void PursueConfiguration(Utf8JsonWriter writer, PursueConfiguration configuration)
    {
        writer.WriteStartObject("configuration");
        var model = configuration.Model;
        writer.WriteStartObject("model");
        writer.WriteBoolean("usesSessionModel", model.UsesSessionModel);
        Optional(writer, "provider", model.Provider);
        Optional(writer, "model", model.Model);
        writer.WriteString("thinking", model.ThinkingEffort.Value);
        Optional(writer, "tier", model.ServiceTier);
        Optional(writer, "speed", model.Speed);
        if (model.ContextWindow is int context)
        {
            writer.WriteNumber("context", context);
        }
        else
        {
            writer.WriteNull("context");
        }

        writer.WriteEndObject();
        var compaction = model.Compaction;
        writer.WriteStartObject("compaction");
        writer.WriteBoolean("usesSessionSetting", !compaction.HasSelection);
        Optional(writer, "provider", compaction.Provider);
        Optional(writer, "model", compaction.Model);
        writer.WriteString("thinking", compaction.ThinkingEffort.Value);
        Optional(writer, "tier", compaction.ServiceTier);
        Optional(writer, "speed", compaction.Speed);
        if (compaction.ContextWindow is int window)
        {
            writer.WriteNumber("context", window);
        }
        else
        {
            writer.WriteNull("context");
        }

        writer.WriteEndObject();
        writer.WriteStartObject("limits");
        var limits = configuration.Limits;
        Limit("continuations", limits.MaximumContinuations);
        Limit("stalls", limits.MaximumStalls);
        Limit("modelCalls", limits.MaximumModelCalls);
        Limit("toolCalls", limits.MaximumToolCalls);
        Limit("durationSeconds", limits.MaximumDurationSeconds);
        Limit("waitSeconds", limits.MaximumWaitSeconds);
        writer.WriteEndObject();
        writer.WriteEndObject();

        void Limit(string name, int? value)
        {
            if (value is int number)
            {
                writer.WriteNumber(name, number);
            }
            else
            {
                writer.WriteNull(name);
            }
        }
    }

    public static void WritePursueCheck(Utf8JsonWriter writer, string name, PursueCheckRecord? check)
    {
        if (check is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        PursueCheckFields(writer, check);
        writer.WriteEndObject();
    }

    public static void PursueCheckFields(Utf8JsonWriter writer, PursueCheckRecord check)
    {
        writer.WriteString("id", check.Id);
        writer.WriteString("objectiveId", check.ObjectiveId);
        writer.WriteString("runId", check.RunId);
        writer.WriteNumber("index", check.Index);
        writer.WriteString("checkedUtc", check.CheckedUtc);
        writer.WriteString("verdict", check.Verdict);
        writer.WriteString("reason", check.Reason);
        writer.WriteString("nextStep", check.NextStep);
        writer.WriteStartArray("evidence");
        foreach (var entry in check.Evidence)
        {
            writer.WriteNumberValue(entry.Number);
        }

        writer.WriteEndArray();
        writer.WriteStartArray("evidenceContent");
        foreach (var entry in check.Evidence)
        {
            writer.WriteStartObject();
            writer.WriteNumber("number", entry.Number);
            writer.WriteString("kind", entry.Kind);
            writer.WriteString("text", entry.Text);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        Strings(writer, "waitFor", check.WaitFor);
        Usage(writer, "usage", check.Usage);
    }

    public static void PursuePage(Utf8JsonWriter writer, PursueCheckPage page)
    {
        Optional(writer, "objectiveId", page.ObjectiveId);
        writer.WriteStartArray("checks");
        foreach (var check in page.Checks)
        {
            writer.WriteStartObject();
            PursueCheckFields(writer, check);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteNumber("nextOffset", page.NextOffset);
        writer.WriteBoolean("hasMore", page.HasMore);
    }

    public static void Pursue(Utf8JsonWriter writer, string name, PursueState? pursue)
    {
        if (pursue is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteString("id", pursue.Id);
        writer.WriteString("runId", pursue.RunId);
        writer.WriteNumber("checkCount", pursue.History.Count);
        WritePursueCheck(writer, "latestCheck", pursue.History.LastOrDefault());
        writer.WriteString("objective", pursue.Objective);
        writer.WriteString("status", PursueState.StatusToken(pursue.Status));
        writer.WriteString("phase", PursueState.PhaseToken(pursue.Phase));
        writer.WriteString("reasonCode", pursue.ReasonCode);
        writer.WriteString("reason", pursue.Reason);
        writer.WriteNumber("checks", pursue.Checks);
        writer.WriteNumber("continuations", pursue.Continuations);
        writer.WriteNumber("stalls", pursue.Stalls);
        writer.WriteString("nextStep", pursue.NextStep);
        writer.WriteEndObject();
    }

    public static string ActivityName(SessionActivity activity) => activity switch
    {
        SessionActivity.Idle => "idle",
        SessionActivity.LoadingTools => "loading_tools",
        SessionActivity.LoadingPlugins => "loading_plugins",
        SessionActivity.Compacting => "compacting",
        SessionActivity.NamingTopic => "naming_topic",
        SessionActivity.WaitingForModel => "waiting_for_model",
        SessionActivity.CheckingObjective => "checking_objective",
        SessionActivity.WaitingForTask => "waiting_for_task",
        SessionActivity.Uploading => "uploading",
        _ => "unknown"
    };

    public static string LoadingKindName(LoadingKind kind) => kind switch
    {
        LoadingKind.ToolSet => "tool_set",
        LoadingKind.Plugin => "plugin",
        LoadingKind.McpServer => "mcp_server",
        _ => "unknown"
    };

    /// <summary>The fields of the server's <c>GET /snapshot</c>, without its interactions.</summary>
    public static void Snapshot(Utf8JsonWriter writer, SessionSnapshot snapshot)
    {
        writer.WriteStartObject();
        Chrome(writer, "chrome", snapshot.Chrome);
        SessionStats(writer, snapshot.Statistics);
        Preferences(writer, "preferences", snapshot.Preferences);
        Commands(writer, "commands", snapshot.Commands.Where(command => command.Name != "attach").ToArray());
        Strings(writer, "promptHistory", snapshot.PromptHistory);
        Items(writer, "conversation", snapshot.Conversation);
        if (snapshot.Live is { } live)
        {
            writer.WriteStartObject("live");
            writer.WriteString("text", AttachmentMarkerText.Display(live.Text));
            writer.WriteString("reasoning", live.Reasoning);
            writer.WriteStartArray("toolCalls");
            foreach (var call in live.ToolCalls)
            {
                writer.WriteStartObject();
                Call(writer, call);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteNumber("retries", live.Retries);
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteNull("live");
        }

        writer.WriteBoolean("turnActive", snapshot.TurnActive);
        writer.WriteString("activity", ActivityName(snapshot.Activity));
        Queue(writer, "queue", snapshot.QueueContent);
        Todos(writer, "todos", snapshot.Todos);
        Pursue(writer, "pursue", snapshot.Pursue);
        StatusFields(writer, "statusFields", snapshot.StatusFields);
        Usage(writer, "usage", snapshot.Usage);
        Usage(writer, "cumulativeUsage", snapshot.CumulativeUsage);
        CacheUsage(writer, "cacheUsage", snapshot.CacheUsage);
        writer.WriteNumber("contextWindow", snapshot.ContextWindow);
        if (snapshot.EstimatedContextTokens is { } estimate)
        {
            writer.WriteNumber("estimatedContextTokens", estimate);
        }
        else
        {
            writer.WriteNull("estimatedContextTokens");
        }

        Side(writer, "side", snapshot.Side);
        writer.WriteStartArray("children");
        foreach (var child in snapshot.Children)
        {
            Child(writer, child, full: false);
        }

        writer.WriteEndArray();
        if (snapshot.LastTurn is { } last)
        {
            writer.WriteStartObject("lastTurn");
            writer.WriteString("reason", last.Result.StopReason.Value);
            writer.WriteNumber("modelCalls", last.Result.ModelCallCount);
            writer.WriteNumber("toolCalls", last.Result.ToolCallCount);
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteNull("lastTurn");
        }

        writer.WriteStartArray("approvals");
        foreach (var passed in snapshot.Approvals)
        {
            writer.WriteStartObject();
            writer.WriteStartObject("call");
            Call(writer, passed.Call);
            writer.WriteEndObject();
            writer.WriteString("reason", passed.Reason.Value);
            writer.WriteString("risk", passed.Classification.Risk.Value);
            writer.WriteString("authority", passed.Classification.Authority.Value);
            writer.WriteString("summary", passed.Classification.Summary);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    internal static void SessionStats(Utf8JsonWriter writer, SessionStatistics? stats)
    {
        if (stats is null)
        {
            writer.WriteNull("sessionStats");
            return;
        }

        writer.WriteStartObject("sessionStats");
        writer.WriteString("sessionId", stats.SessionId);
        writer.WriteString("startedUtc", stats.StartedUtc);
        writer.WriteNumber("turns", stats.Turns);
        writer.WriteNumber("modelCalls", stats.ModelCalls);
        writer.WriteNumber("toolCalls", stats.ToolCalls);
        writer.WriteStartObject("context");
        writer.WriteNumber("capacity", stats.ContextWindow);
        WriteUsageCount(writer, "usedTokens", stats.UsedTokens);
        WriteUsageCount(writer, "remainingTokens", stats.RemainingTokens);
        Percent("usedPercent", stats.UsedPercent);
        Percent("remainingPercent", stats.RemainingPercent);
        writer.WriteBoolean("estimated", stats.EstimatedContextTokens.HasValue);
        writer.WriteEndObject();

        Tokens("lastRequest", stats.LastRequest, stats.LastRequestCache, null);
        Tokens("cumulative", stats.Cumulative, stats.SessionCache, stats.ReportedReasoningTokens);

        var metrics = stats.Metrics;
        writer.WriteStartObject("performance");
        Number("firstTokenMs", metrics.FirstTokenTicks / (double)TimeSpan.TicksPerMillisecond);
        Number("durationMs", metrics.RequestTicks / (double)TimeSpan.TicksPerMillisecond);
        Number("outputTokensPerSecond", metrics.GetOutputRate());
        Number("averageOutputTokensPerSecond", metrics.GetAverageRate());
        writer.WriteNumber("retries", metrics.Retries);
        writer.WriteEndObject();

        writer.WriteStartObject("compaction");
        writer.WriteNumber("count", metrics.Compactions);
        if (metrics.LastCompactionUtc is { } completed)
        {
            writer.WriteString("lastCompletedUtc", completed);
        }
        else
        {
            writer.WriteNull("lastCompletedUtc");
        }
        Number("lastDurationMs", metrics.LastCompactionTicks / (double)TimeSpan.TicksPerMillisecond);
        writer.WriteEndObject();

        writer.WriteStartObject("tools");
        writer.WriteNumber("succeeded", metrics.Succeeded);
        writer.WriteNumber("failed", metrics.Failed);
        writer.WriteNumber("rejected", metrics.Rejected);
        Number("successRatePercent", metrics.GetSuccessRate());
        writer.WriteEndObject();
        writer.WriteEndObject();

        void Tokens(string name, TokenUsage? usage, SessionCacheUsage? cache, long? reasoning)
        {
            writer.WriteStartObject(name);
            WriteUsageCount(writer, "inputTokens", usage?.InputTokenCount);
            WriteUsageCount(writer, "outputTokens", usage?.OutputTokenCount);
            WriteUsageCount(writer, "reasoningTokens", usage?.ReasoningTokenCount ?? reasoning);
            WriteUsageCount(writer, "totalTokens", usage?.TotalTokenCount);
            if (cache is null)
            {
                writer.WriteNull("cache");
            }
            else
            {
                writer.WriteStartObject("cache");
                CacheFields(writer, cache);
                Percent("hitRatePercent", cache.GetReadRatePercent());
                Percent("missRatePercent", cache.GetMissRatePercent());
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }

        void Percent(string name, decimal? value)
        {
            if (value.HasValue)
            {
                writer.WriteNumber(name, value.Value);
            }
            else
            {
                writer.WriteNull(name);
            }
        }

        void Number(string name, double? value)
        {
            if (value.HasValue)
            {
                writer.WriteNumber(name, value.Value);
            }
            else
            {
                writer.WriteNull(name);
            }
        }
    }

    internal static void CacheUsage(Utf8JsonWriter writer, string name, SessionCacheUsage? cache)
    {
        if (cache is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        CacheFields(writer, cache);
        writer.WriteEndObject();
    }

    // Rows keep scope, provider, and model separate so a client can group them as it likes.
    private static void CacheBreakdown(Utf8JsonWriter writer, IReadOnlyList<SessionCacheBreakdown> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        writer.WriteStartArray("cacheBreakdown");
        foreach (var row in rows)
        {
            writer.WriteStartObject();
            writer.WriteString("scope", row.Scope);
            Optional(writer, "provider", row.Provider);
            Optional(writer, "model", row.Model);
            CacheFields(writer, row.Usage);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void CacheFields(Utf8JsonWriter writer, SessionCacheUsage cache)
    {
        writer.WriteNumber("requestCount", cache.RequestCount);
        WriteUsageCount(writer, "inputTokens", cache.InputTokens);
        WriteUsageCount(writer, "missTokens", cache.MissTokens);
        WriteUsageCount(writer, "readTokens", cache.ReadTokens);
        writer.WriteNumber("inputReports", cache.InputReports);
        writer.WriteNumber("missReports", cache.MissReports);
        WriteUsageCount(writer, "writeTokens", cache.WriteTokens);
        writer.WriteNumber("readReports", cache.ReadReports);
        writer.WriteNumber("writeReports", cache.WriteReports);
        writer.WriteNumber("comparableRequests", cache.ComparableRequests);
        writer.WriteNumber("comparableInputTokens", cache.ComparableInputTokens);
        writer.WriteNumber("comparableReadTokens", cache.ComparableReadTokens);
        if (cache.GetReadRatePercent() is { } rate)
        {
            writer.WriteNumber("readRatePercent", rate);
        }
        else
        {
            writer.WriteNull("readRatePercent");
        }

        if (cache.WritesByLifetime.Count > 0)
        {
            writer.WriteStartArray("writesByLifetime");
            foreach (var writes in cache.WritesByLifetime)
            {
                writer.WriteStartObject();
                writer.WriteNumber("lifetimeSeconds", writes.LifetimeSeconds);
                writer.WriteNumber("tokens", writes.Tokens);
                writer.WriteNumber("reports", writes.Reports);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }
    }

    private static void WriteUsageCount(Utf8JsonWriter writer, string name, long? count)
    {
        if (count is long value)
        {
            writer.WriteNumber(name, value);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    public static void Optional(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    public static void Date(Utf8JsonWriter writer, string name, DateTimeOffset? value)
    {
        if (value is { } date)
        {
            writer.WriteString(name, date);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    private static void Definitions(Utf8JsonWriter writer, string name, IEnumerable<ToolDefinition> definitions)
    {
        writer.WriteStartArray(name);
        foreach (var definition in definitions)
        {
            writer.WriteStartObject();
            writer.WriteString("name", definition.Name);
            Optional(writer, "description", definition.Description);
            writer.WriteString("inputKind", definition.Input.Kind.Value);
            if (definition.Input is JsonToolInput json)
            {
                writer.WritePropertyName("schema");
                json.Schema.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }
}
