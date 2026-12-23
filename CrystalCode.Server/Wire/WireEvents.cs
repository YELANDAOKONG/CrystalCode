using System.Text.Json;

using Crystal.Chat;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;

namespace CrystalCode.Server.Wire;

/// <summary>
/// The wire type and payload for every <see cref="SessionEvent"/> and every
/// Crystal <see cref="ChatStreamEvent"/>. The parity test fails when the
/// engine or Crystal adds a type this map does not name.
/// </summary>
public static class WireEvents
{
    public static IReadOnlyDictionary<Type, string> SessionTypes { get; } = new Dictionary<Type, string>
    {
        [typeof(SessionStarted)] = "session.started",
        [typeof(ChromeChanged)] = "chrome.changed",
        [typeof(PreferencesChanged)] = "preferences.changed",
        [typeof(SessionOptionsChanged)] = "options.changed",
        [typeof(StatusFieldsChanged)] = "status-fields.changed",
        [typeof(SlashCommandsChanged)] = "commands.changed",
        [typeof(PromptHistoryLoaded)] = "prompt-history.loaded",
        [typeof(ImageHistoryInvalidated)] = "attachments.invalidated",
        [typeof(ActivityChanged)] = "activity.changed",
        [typeof(LoadingProgressed)] = "loading.progressed",
        [typeof(UserMessageSent)] = "message.sent",
        [typeof(UserMessageRecalled)] = "message.recalled",
        [typeof(TurnStarted)] = "turn.started",
        [typeof(TurnBudgetChanged)] = "turn.budget",
        [typeof(TurnFinished)] = "turn.finished",
        [typeof(ModelRoundStarted)] = "round.started",
        [typeof(ModelRoundFinished)] = "round.finished",
        [typeof(ApprovalDecisionReported)] = "approval.decision",
        [typeof(OperatorInputUnavailable)] = "input.unavailable",
        [typeof(ModelRoundClosed)] = "round.closed",
        [typeof(StreamReceived)] = "stream",
        [typeof(ToolCallsIssued)] = "tools.called",
        [typeof(ToolResultsReceived)] = "tools.results",
        [typeof(RetryScheduled)] = "retry.scheduled",
        [typeof(UsageChanged)] = "usage.changed",
        [typeof(CacheUsageChanged)] = "cache-usage.changed",
        [typeof(AttachmentUploadsChanged)] = "attachments.uploads",
        [typeof(ContextEstimated)] = "context.estimated",
        [typeof(QueueChanged)] = "queue.changed",
        [typeof(BashPreviewChanged)] = "bash.preview",
        [typeof(BackgroundTaskChanged)] = "bash.task",
        [typeof(TodosChanged)] = "todos.changed",
        [typeof(PursueChanged)] = "pursue.changed",
        [typeof(PursueChecked)] = "pursue.checked",
        [typeof(HistoryReplayed)] = "conversation.replayed",
        [typeof(ConversationCleared)] = "conversation.cleared",
        [typeof(CompactionStarted)] = "compaction.started",
        [typeof(CompactionFinished)] = "compaction.finished",
        [typeof(NoteWritten)] = "note",
        [typeof(ErrorWritten)] = "error",
        [typeof(HelpRequested)] = "report.help",
        [typeof(ModelsReported)] = "report.models",
        [typeof(AccessReported)] = "report.access",
        [typeof(StatusReported)] = "report.status",
        [typeof(StatsReported)] = "report.stats",
        [typeof(ToolsListed)] = "report.tools",
        [typeof(TodosListed)] = "report.todos",
        [typeof(DocumentWritten)] = "report.document",
        [typeof(SideQuestionSnapshot)] = "side.changed",
        [typeof(ApprovalPassed)] = "approval.passed",
        [typeof(ApprovalReviewing)] = "approval.reviewing",
        [typeof(ChildSessionChanged)] = "child.changed",
        [typeof(ChildEventReceived)] = "child.event",
        [typeof(ChildViewRequested)] = "child.view"
    };

    public static IReadOnlyDictionary<Type, string> StreamTypes { get; } = new Dictionary<Type, string>
    {
        [typeof(ChatTextDelta)] = "stream.text",
        [typeof(ChatReasoningTextDelta)] = "stream.reasoning",
        [typeof(ChatReasoningStateReceived)] = "stream.reasoning-state",
        [typeof(ChatToolCallDelta)] = "stream.tool-call",
        [typeof(ChatCandidateCompleted)] = "stream.completed",
        [typeof(ChatUsageReceived)] = "stream.usage"
    };

    /// <summary>
    /// True for events that answer one client's request. They go only to the
    /// client named by <see cref="SessionEvent.Origin"/>; with no origin they
    /// go to everyone.
    /// </summary>
    public static bool IsReply(SessionEvent sessionEvent) => sessionEvent is NoteWritten
        or ErrorWritten { TurnFailure: false }
        or HelpRequested
        or AccessReported
        or ModelsReported
        or StatusReported
        or StatsReported
        or ToolsListed
        or TodosListed
        or DocumentWritten
        or ChildViewRequested;

    /// <summary>The wire type, with child events unwrapped to their inner type.</summary>
    public static string Type(SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        return sessionEvent switch
        {
            ChildEventReceived child => Type(child.Event),
            StreamReceived stream => StreamTypes.TryGetValue(stream.StreamEvent.GetType(), out var streamType)
                ? streamType
                : "stream.unknown",
            _ => SessionTypes.TryGetValue(sessionEvent.GetType(), out var type) ? type : "unknown"
        };
    }

    /// <summary>Writes the <c>data</c> object for <paramref name="sessionEvent"/>.</summary>
    public static void Data(Utf8JsonWriter writer, SessionEvent sessionEvent, TimeSpan? lastTurnElapsed = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(sessionEvent);
        writer.WriteStartObject("data");
        WriteFields(writer, sessionEvent is ChildEventReceived child ? child.Event : sessionEvent);
        if (sessionEvent is TurnFinished && lastTurnElapsed is { } elapsed)
        {
            writer.WriteNumber("elapsedMilliseconds", (long)elapsed.TotalMilliseconds);
        }

        writer.WriteEndObject();
    }

    private static void WriteFields(Utf8JsonWriter writer, SessionEvent sessionEvent)
    {
        switch (sessionEvent)
        {
            case SessionStarted started:
                WireWriter.Chrome(writer, "chrome", started.Chrome);
                break;
            case ChromeChanged changed:
                WireWriter.Chrome(writer, "chrome", changed.Chrome);
                break;
            case PreferencesChanged preferences:
                WireWriter.Preferences(writer, "preferences", preferences.Preferences);
                break;
            case SessionOptionsChanged options:
                WireWriter.Options(writer, "options", options.Options);
                break;
            case StatusFieldsChanged fields:
                writer.WriteStartArray("fields");
                foreach (var field in fields.Fields)
                {
                    writer.WriteStartObject();
                    writer.WriteString("name", field.Name);
                    writer.WriteString("text", field.Text);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                break;
            case SlashCommandsChanged commands:
                WireWriter.SessionCommands(writer, "commands", commands.Commands);
                break;
            case PromptHistoryLoaded history:
                WireWriter.Strings(writer, "entries", history.Entries);
                break;
            case ActivityChanged activity:
                writer.WriteString("activity", ActivityName(activity.Activity));
                break;
            case LoadingProgressed loading:
                writer.WriteString("kind", LoadingKindName(loading.Kind));
                writer.WriteString("name", loading.Name);
                break;
            case UserMessageSent sent:
                WireWriter.MessageContent(writer, sent.Content ?? SessionContent.Literal(sent.Text));
                break;
            case UserMessageRecalled recalled:
                WireWriter.MessageContent(writer, recalled.Content ?? SessionContent.Literal(recalled.Text));
                break;
            case TurnFinished finished:
                writer.WriteString("reason", finished.Result.StopReason.Value);
                writer.WriteNumber("modelCalls", finished.Result.ModelCallCount);
                writer.WriteNumber("toolCalls", finished.Result.ToolCallCount);
                WireWriter.Usage(writer, "turnUsage", finished.Result.AccumulatedUsage);
                WireWriter.Usage(writer, "usage", finished.Usage);
                WireWriter.Usage(writer, "cumulativeUsage", finished.CumulativeUsage);
                writer.WriteNumber("contextWindow", finished.ContextWindow);
                break;
            case ModelRoundFinished round:
                writer.WriteString("reason", round.Reason);
                WireWriter.Usage(writer, "usage", round.Usage);
                break;
            case ApprovalDecisionReported decision:
                writer.WriteString("callId", decision.CallId);
                writer.WriteString("stage", decision.Stage);
                writer.WriteString("outcome", decision.Outcome);
                writer.WriteString("reason", decision.Reason);
                break;
            case OperatorInputUnavailable unavailable:
                writer.WriteString("source", unavailable.Source);
                WireWriter.Optional(writer, "callId", unavailable.CallId);
                break;
            case StreamReceived stream:
                Stream(writer, stream.StreamEvent);
                if (stream.EstimatedTokens is int estimatedTokens)
                {
                    writer.WriteNumber("estimatedTokens", estimatedTokens);
                }
                break;
            case ToolCallsIssued calls:
                WireWriter.Calls(writer, "calls", calls.Calls);
                break;
            case ToolResultsReceived results:
                writer.WriteStartArray("results");
                foreach (var result in results.Results)
                {
                    writer.WriteStartObject();
                    WireWriter.Result(writer, result);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                break;
            case RetryScheduled retry:
                writer.WriteNumber("attempt", retry.Attempt.Attempt);
                writer.WriteString("message", retry.Attempt.Message);
                writer.WriteNumber("delayMilliseconds", (long)retry.Attempt.Delay.TotalMilliseconds);
                break;
            case UsageChanged usage:
                WireWriter.Usage(writer, "usage", usage.Usage);
                WireWriter.Usage(writer, "cumulativeUsage", usage.CumulativeUsage);
                writer.WriteNumber("contextWindow", usage.ContextWindow);
                writer.WriteBoolean("interim", usage.Interim);
                break;
            case ContextEstimated estimated:
                writer.WriteNumber("tokens", estimated.Tokens);
                break;
            case CacheUsageChanged cache:
                WireWriter.CacheUsage(writer, "cacheUsage", cache.Usage);
                break;
            case AttachmentUploadsChanged uploads:
                writer.WriteNumber("reused", uploads.Reused);
                writer.WriteNumber("total", uploads.Total);
                break;
            case TurnBudgetChanged budget:
                WireWriter.TurnBudget(writer, "model", budget.Model);
                WireWriter.TurnBudget(writer, "tool", budget.Tool);
                break;
            case QueueChanged queue:
                WireWriter.Queue(writer, "items", queue.Content);
                break;
            case BashPreviewChanged preview:
                writer.WriteString("id", preview.Id);
                writer.WriteString("text", preview.Text);
                writer.WriteBoolean("finished", preview.Finished);
                break;
            case BackgroundTaskChanged change:
                writer.WriteStartObject("task");
                WireWriter.BackgroundTask(writer, change.Task);
                writer.WriteEndObject();
                writer.WriteString("text", change.Text);
                break;
            case TodosChanged todos:
                WireWriter.Todos(writer, "items", todos.Items);
                break;
            case TodosListed todos:
                WireWriter.Todos(writer, "items", todos.Items);
                break;
            case PursueChanged pursue:
                WireWriter.Pursue(writer, "pursue", pursue.Pursue);
                break;
            case PursueChecked pursueChecked:
                if (pursueChecked.Check is { } check)
                {
                    WireWriter.PursueCheckFields(writer, check);
                    break;
                }

                writer.WriteNumber("index", pursueChecked.Index);
                writer.WriteString("verdict", pursueChecked.Verdict);
                writer.WriteString("reason", pursueChecked.Reason);
                writer.WriteString("nextStep", pursueChecked.NextStep);
                writer.WriteStartArray("evidence");
                foreach (var entry in pursueChecked.Evidence)
                {
                    writer.WriteNumberValue(entry);
                }

                writer.WriteEndArray();
                WireWriter.Usage(writer, "usage", pursueChecked.Usage);
                break;
            case DocumentWritten written:
                WireWriter.Document(writer, "document", written.Document);
                break;
            case HistoryReplayed replayed:
                WireWriter.Items(writer, "items", replayed.Items);
                break;
            case CompactionStarted started:
                writer.WriteString("id", started.Id);
                writer.WriteBoolean("manual", started.Manual);
                break;
            case CompactionFinished finished:
                writer.WriteString("id", finished.Id);
                writer.WriteString("status", finished.Status);
                WireWriter.Optional(writer, "summary", finished.Summary);
                writer.WriteBoolean("shown", finished.Shown);
                break;
            case NoteWritten note:
                writer.WriteString("text", note.Text);
                break;
            case ModelsReported catalog:
                writer.WriteStartArray("models");
                foreach (var entry in catalog.Models)
                {
                    writer.WriteStartObject();
                    writer.WriteString("provider", entry.Provider.Value);
                    writer.WriteString("model", entry.Model);
                    writer.WriteBoolean("current", entry == catalog.Current);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                break;
            case AccessReported access:
                WireWriter.AccessFields(writer, access.Listing);
                break;
            case ErrorWritten error:
                writer.WriteString("text", error.Failure?.ToDisplayText() ?? error.Text);
                writer.WriteBoolean("turnFailure", error.TurnFailure);
                if (error.Failure is { } failure)
                {
                    WireWriter.Failure(writer, "failure", failure);
                }
                break;
            case HelpRequested help:
                WireWriter.SessionCommands(writer, "builtIn", BuiltInHelp());
                WireWriter.Commands(writer, "plugins", help.PluginCommands);
                break;
            case StatusReported status:
                writer.WriteBoolean("full", status.Full);
                WireWriter.Status(writer, "status", status.Status);
                break;
            case StatsReported stats:
                writer.WriteBoolean("allWorkspaces", stats.AllWorkspaces);
                WireWriter.Stats(writer, "report", stats.Report);
                break;
            case ToolsListed tools:
                WireWriter.ToolCatalog(writer, "report", tools.Report);
                break;
            case SideQuestionSnapshot side:
                WireWriter.Side(writer, "side", side);
                break;
            case ApprovalPassed passed:
                ApprovalPassedFields(writer, passed);
                break;
            case ApprovalReviewing reviewing:
                writer.WriteStartObject("call");
                WireWriter.Call(writer, reviewing.Call);
                writer.WriteEndObject();
                writer.WriteString("stage", reviewing.Stage.Value);
                break;
            case ChildSessionChanged changed:
                writer.WritePropertyName("child");
                WireWriter.Child(writer, changed.Child, full: false);
                writer.WriteString("invocationId", changed.InvocationId);
                break;
            case ChildViewRequested view:
                WireWriter.Optional(writer, "childSessionId", view.ChildSessionId);
                break;
            default:
                break;
        }
    }

    private static void Stream(Utf8JsonWriter writer, ChatStreamEvent streamEvent)
    {
        switch (streamEvent)
        {
            case ChatTextDelta text:
                writer.WriteNumber("candidate", text.CandidateIndex);
                writer.WriteNumber("item", text.ItemIndex);
                writer.WriteString("role", text.Role.Value);
                writer.WriteString("delta", AttachmentMarkerText.Display(text.Text));
                break;
            case ChatReasoningTextDelta reasoning:
                writer.WriteNumber("candidate", reasoning.CandidateIndex);
                writer.WriteNumber("item", reasoning.ItemIndex);
                writer.WriteNumber("segment", reasoning.TextSegmentIndex);
                writer.WriteString("kind", reasoning.Kind.Value);
                writer.WriteString("delta", reasoning.Text);
                break;
            case ChatReasoningStateReceived state:
                // Opaque provider state stays on the server.
                writer.WriteNumber("candidate", state.CandidateIndex);
                writer.WriteNumber("item", state.ItemIndex);
                writer.WriteString("format", state.State.Format);
                break;
            case ChatToolCallDelta call:
                writer.WriteNumber("candidate", call.CandidateIndex);
                writer.WriteNumber("item", call.ItemIndex);
                writer.WriteString("callIdDelta", call.CallIdDelta);
                writer.WriteString("nameDelta", call.NameDelta);
                writer.WriteString("argumentsDelta", call.ArgumentsDelta);
                writer.WriteString("inputKind", call.InputKind.Value);
                break;
            case ChatCandidateCompleted completed:
                writer.WriteNumber("candidate", completed.CandidateIndex);
                writer.WriteString("finishReason", completed.FinishReason.Value);
                break;
            case ChatUsageReceived usage:
                WireWriter.Usage(writer, "usage", usage.Usage);
                break;
            default:
                break;
        }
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

    private static IReadOnlyList<SlashCompletion> BuiltInHelp() =>
        [.. SlashCatalog.BuiltIn.Select(static spec => new SlashCompletion(spec.Name, spec.Help, [spec.Name, .. spec.Aliases]))];

    /// <summary>The fields of <c>approval.passed</c>, also used by each snapshot <c>approvals</c> entry.</summary>
    internal static void ApprovalPassedFields(Utf8JsonWriter writer, ApprovalPassed passed)
    {
        writer.WriteStartObject("call");
        WireWriter.Call(writer, passed.Call);
        writer.WriteEndObject();
        WireWriter.Classification(writer, "classification", passed.Classification);
        writer.WriteString("reason", passed.Reason.Value);
        WireWriter.Verdict(writer, "review", passed.Review);
        WireWriter.Verdict(writer, "extendedReview", passed.ExtendedReview);
    }
}
