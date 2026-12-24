using System.Globalization;
using System.Text.Json;

using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Bridge.Transport;
using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Todos;

namespace CrystalCode.Bridge.Wire;

/// <summary>
/// Maps engine events onto ACP <c>session/update</c> notifications. Every
/// update carries <c>_meta.crystal.event</c> with the engine event name.
/// Engine state with no ACP shape goes out as a <c>_crystal/*</c>
/// notification; <see cref="Unmapped"/> lists the events that are neither,
/// with the reason, so the parity test can tell a deliberate gap from a
/// forgotten one. Child events go to <see cref="ChildUpdates"/>.
/// </summary>
internal sealed class SessionUpdates
{
    private const string TodoPlanId = "todos";

    /// <summary>Engine events Bridge does not send, and why.</summary>
    public static IReadOnlyDictionary<Type, string> Unmapped { get; } = new Dictionary<Type, string>
    {
        [typeof(UserMessageSent)] = "The client shows the prompt it sent; session/load replays it from the archive",
        [typeof(TurnStarted)] = "Ends in the session/prompt response, not an update",
        [typeof(TurnFinished)] = "Ends in the session/prompt response, not an update",
        [typeof(ModelRoundStarted)] = "ACP streams message and tool updates independently of model requests",
        [typeof(ModelRoundFinished)] = "ACP reports turn usage in session/prompt",
        [typeof(ApprovalDecisionReported)] = "ACP uses permission requests and the existing review and tool updates",
        [typeof(OperatorInputUnavailable)] = "ACP reports the form interaction through its existing request path"
    };

    /// <summary>Engine events Bridge sends as session updates.</summary>
    public static IReadOnlyList<Type> Mapped { get; } =
    [
        typeof(SessionStarted),
        typeof(ChromeChanged),
        typeof(PreferencesChanged),
        typeof(SessionOptionsChanged),
        typeof(SlashCommandsChanged),
        typeof(StreamReceived),
        typeof(ModelRoundClosed),
        typeof(RetryScheduled),
        typeof(UsageChanged),
        typeof(ContextEstimated),
        typeof(ToolCallsIssued),
        typeof(ToolResultsReceived),
        typeof(ApprovalReviewing),
        typeof(ApprovalPassed),
        typeof(TodosChanged),
        typeof(HistoryReplayed),
        typeof(ConversationCleared),
        typeof(HelpRequested),
        typeof(AccessReported),
        typeof(ModelsReported),
        typeof(StatusReported),
        typeof(StatsReported),
        typeof(ToolsListed),
        typeof(TodosListed),
        typeof(DocumentWritten),
        typeof(NoteWritten),
        typeof(ErrorWritten),
        typeof(CompactionStarted),
        typeof(CompactionFinished),
        typeof(ChildSessionChanged),
        typeof(ChildEventReceived)
    ];

    /// <summary>Engine events Bridge sends only as <c>_crystal/*</c> notifications.</summary>
    public static IReadOnlyList<Type> Notified { get; } =
    [
        typeof(StatusFieldsChanged),
        typeof(CacheUsageChanged),
        typeof(AttachmentUploadsChanged),
        typeof(TurnBudgetChanged),
        typeof(PromptHistoryLoaded),
        typeof(ImageHistoryInvalidated),
        typeof(ActivityChanged),
        typeof(LoadingProgressed),
        typeof(UserMessageRecalled),
        typeof(BashPreviewChanged),
        typeof(BackgroundTaskChanged),
        typeof(QueueChanged),
        typeof(SideQuestionSnapshot),
        typeof(PursueChanged),
        typeof(PursueChecked),
        typeof(ChildViewRequested)
    ];

    /// <summary>Every Crystal stream event, and what Bridge does with it.</summary>
    public static IReadOnlyDictionary<Type, string> StreamEvents { get; } = new Dictionary<Type, string>
    {
        [typeof(ChatTextDelta)] = "agent_message_chunk",
        [typeof(ChatReasoningTextDelta)] = "agent_thought_chunk",
        [typeof(ChatToolCallDelta)] = "tool_call on first sight",
        [typeof(ChatReasoningStateReceived)] = "Dropped: opaque reasoning state never leaves the process",
        [typeof(ChatUsageReceived)] = "UsageChanged carries the totals as usage_update",
        [typeof(ChatCandidateCompleted)] = "No update; the next round gets a new messageId"
    };

    private readonly Action<Action<Utf8JsonWriter>> _send;
    private readonly Func<string?> _workspace;
    private readonly bool _notices;
    private readonly bool _booleans;
    private readonly bool _compaction;
    private readonly Action<string, Action<Utf8JsonWriter>> _crystal;
    private readonly Func<ResourceKind, int, (string MimeType, string? FileName, ReadOnlyMemory<byte>? Data, Uri? Uri)?> _attachment;
    private readonly object _gate = new();
    private readonly HashSet<string> _announced = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _streamingCalls = [];
    private readonly ReasoningStreamText _thoughtText = new();
    private readonly bool _extensions;
    private readonly bool _forms;
    private readonly bool _planOperations;
    private bool _todoPlanVisible;
    private int _round;
    private int _reports;
    private int _replays;
    private readonly IReadOnlySet<string>? _offered;
    private IReadOnlyList<SessionOption> _options = [];
    private SessionPendingSettings _pending = SessionPendingSettings.None;
    private string? _mode;
    private int _contextWindow;
    private readonly Func<string, string> _untitled;
    private string? _reportedWorkspace;
    private string _reportedTopic = string.Empty;
    private string _engineSessionId = string.Empty;

    /// <param name="send">Writes one <c>update</c> object; the caller wraps it in <c>session/update</c>.</param>
    /// <param name="workspace">The live workspace root, for locations and diffs.</param>
    /// <param name="notices">The client advertised <c>session.notices</c>.</param>
    /// <param name="booleans">The client advertised boolean config options.</param>
    /// <param name="attachment">Media for a replayed attachment.</param>
    /// <param name="compaction">The client advertised <c>session.compaction</c>.</param>
    /// <param name="crystal">Sends one <c>_crystal/*</c> notification: method, then its fields after <c>sessionId</c>.</param>
    /// <param name="offered">The option ids the client sees, or null for every option.</param>
    /// <param name="untitled">
    /// Title for the given engine session id when the topic is empty, using
    /// the saved first user message or an empty string when there is none.
    /// A client retains its displayed title when the field is omitted.
    /// </param>
    /// <param name="planOperations">The client advertised <c>plan</c>.</param>
    public SessionUpdates(
        Action<Action<Utf8JsonWriter>> send,
        Func<string?> workspace,
        bool notices,
        bool booleans = false,
        Func<ResourceKind, int, (string MimeType, string? FileName, ReadOnlyMemory<byte>? Data, Uri? Uri)?>? attachment = null,
        bool compaction = false,
        Action<string, Action<Utf8JsonWriter>>? crystal = null,
        IReadOnlySet<string>? offered = null,
        bool extensions = false,
        bool forms = false,
        Func<string, string>? untitled = null,
        bool planOperations = false)
    {
        ArgumentNullException.ThrowIfNull(send);
        ArgumentNullException.ThrowIfNull(workspace);
        _send = send;
        _workspace = workspace;
        _notices = notices;
        _extensions = extensions;
        _forms = forms;
        _planOperations = planOperations;
        _booleans = booleans;
        _compaction = compaction;
        _offered = offered;
        _crystal = crystal ?? (static (_, _) => { });
        _attachment = attachment ?? (static (_, _) => null);
        _untitled = untitled ?? (static _ => string.Empty);
    }

    /// <summary>The last option catalog the engine published, whether or not the client sees it.</summary>
    public IReadOnlyList<SessionOption> Options
    {
        get
        {
            lock (_gate)
            {
                return _options;
            }
        }
    }

    /// <summary>The published options the client sees; a hidden one cannot be set through ACP.</summary>
    public IReadOnlyList<SessionOption> OfferedOptions
    {
        get
        {
            lock (_gate)
            {
                return Offered(_options);
            }
        }
    }

    public void Apply(SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        lock (_gate)
        {
            switch (sessionEvent)
            {
                case SessionOptionsChanged options:
                    OptionsChanged(options.Options);
                    break;
                case SlashCommandsChanged commands:
                    Commands(commands.Commands);
                    break;
                case SessionStarted started:
                    _engineSessionId = started.Chrome.SessionId;
                    _reportedWorkspace = started.Chrome.WorkspaceRoot;
                    _reportedTopic = started.Chrome.Topic;
                    RememberContextWindow(started.Chrome.ContextWindow);
                    Chrome(started.Chrome);
                    break;
                case ChromeChanged changed:
                    // The option catalog carries the values; this keeps the plain chrome.
                    RememberContextWindow(changed.Chrome.ContextWindow);
                    ReportSessionInfo(changed.Chrome);
                    Chrome(changed.Chrome);
                    PendingChanged(changed.Chrome.Pending);
                    break;
                case PreferencesChanged preferences:
                    _crystal("_crystal/preferences", writer => CrystalWire.Preferences(writer, "preferences", preferences.Preferences));
                    break;
                case StatusFieldsChanged fields:
                    _crystal("_crystal/statusFields", writer => CrystalWire.StatusFields(writer, "fields", fields.Fields));
                    break;
                case CacheUsageChanged cache:
                    _crystal("_crystal/cacheUsage", writer => CrystalWire.CacheUsage(writer, "cacheUsage", cache.Usage));
                    break;
                case AttachmentUploadsChanged uploads:
                    _crystal("_crystal/attachmentUploads", writer =>
                    {
                        writer.WriteNumber("reused", uploads.Reused);
                        writer.WriteNumber("total", uploads.Total);
                    });
                    break;
                case TurnBudgetChanged budget:
                    _crystal("_crystal/turnBudget", writer =>
                    {
                        CrystalWire.TurnBudget(writer, "model", budget.Model);
                        CrystalWire.TurnBudget(writer, "tool", budget.Tool);
                    });
                    break;
                case PromptHistoryLoaded history:
                    _crystal("_crystal/promptHistory", writer => CrystalWire.Strings(writer, "entries", history.Entries));
                    break;
                case ImageHistoryInvalidated:
                    _crystal("_crystal/attachmentsInvalidated", static _ => { });
                    break;
                case ActivityChanged activity:
                    _crystal("_crystal/activity", writer => writer.WriteString("activity", CrystalWire.ActivityName(activity.Activity)));
                    break;
                case LoadingProgressed loading:
                    _crystal("_crystal/loading", writer =>
                    {
                        writer.WriteString("kind", CrystalWire.LoadingKindName(loading.Kind));
                        writer.WriteString("name", loading.Name);
                    });
                    break;
                case UserMessageRecalled recalled:
                    _crystal("_crystal/recalled", writer =>
                    {
                        CrystalWire.MessageContent(writer, recalled.Content ?? SessionContent.Literal(recalled.Text), draft: true);
                    });
                    break;
                case BashPreviewChanged preview:
                    _crystal("_crystal/bash/preview", writer =>
                    {
                        writer.WriteString("id", preview.Id);
                        writer.WriteString("text", preview.Text);
                        writer.WriteBoolean("finished", preview.Finished);
                    });
                    break;
                case BackgroundTaskChanged change:
                    _crystal("_crystal/bash/task", writer =>
                    {
                        writer.WriteStartObject("task");
                        CatalogWire.BackgroundTask(writer, change.Task);
                        writer.WriteEndObject();
                        writer.WriteString("text", change.Text);
                    });
                    break;
                case QueueChanged queue:
                    _crystal("_crystal/queue", writer => CrystalWire.Queue(writer, "items", queue.Content));
                    break;
                case PursueChanged pursue:
                    _crystal("_crystal/pursue", writer => CrystalWire.Pursue(writer, "pursue", pursue.Pursue));
                    break;
                case PursueChecked pursueChecked:
                    _crystal("_crystal/pursueChecked", writer =>
                    {
                        if (pursueChecked.Check is { } check)
                        {
                            CrystalWire.PursueCheckFields(writer, check);
                            return;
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
                        CrystalWire.Usage(writer, "usage", pursueChecked.Usage);
                    });
                    break;
                case SideQuestionSnapshot side:
                    _crystal("_crystal/side", writer => CrystalWire.Side(writer, "side", side));
                    break;
                case ChildViewRequested view:
                    _crystal("_crystal/childView", writer => CrystalWire.Optional(writer, "childSessionId", view.ChildSessionId));
                    break;
                case CompactionStarted started:
                    CompactionStart(started);
                    break;
                case CompactionFinished finished:
                    CompactionEnd(finished);
                    break;
                case StreamReceived stream:
                    Stream(stream.StreamEvent, stream.EstimatedTokens);
                    break;
                case ModelRoundClosed:
                    _round++;
                    _streamingCalls.Clear();
                    _thoughtText.Reset();
                    break;
                case RetryScheduled retry:
                    Notice("warning", "Retrying the model request", $"Attempt {retry.Attempt.Attempt}: {retry.Attempt.Message}", "RetryScheduled");
                    _streamingCalls.Clear();
                    _thoughtText.Reset();
                    break;
                case UsageChanged usage:
                    Usage(usage);
                    break;
                case ContextEstimated estimated:
                    Update("usage_update", "ContextEstimated", writer =>
                    {
                        writer.WriteNumber("used", Math.Max(0, estimated.Tokens));
                        writer.WriteNumber("size", Math.Max(0, CurrentContextWindow()));
                    }, crystal => crystal.WriteBoolean("estimate", true));
                    break;
                case ToolCallsIssued calls:
                    foreach (var call in calls.Calls)
                    {
                        Issue(call);
                    }

                    break;
                case ToolResultsReceived results:
                    foreach (var result in results.Results)
                    {
                        Result(result);
                    }

                    break;
                case ApprovalReviewing reviewing:
                    Approval(reviewing.Call, null, "ApprovalReviewing", writer =>
                    {
                        writer.WriteString("stage", reviewing.Stage.Value);
                        writer.WriteString("state", "reviewing");
                    });
                    break;
                case ApprovalPassed passed:
                    Approval(passed.Call, "in_progress", "ApprovalPassed", writer =>
                    {
                        writer.WriteString("state", "passed");
                        writer.WriteString("reason", passed.Reason.Value);
                        writer.WriteString("risk", passed.Classification.Risk.Value);
                        writer.WriteString("authority", passed.Classification.Authority.Value);
                        writer.WriteString("summary", passed.Classification.Summary);
                        Verdict(writer, "review", passed.Review);
                        Verdict(writer, "extendedReview", passed.ExtendedReview);
                    });
                    break;
                case TodosChanged todos:
                    Plan(todos.Items);
                    break;
                case HistoryReplayed replayed:
                    Replay(replayed.Items);
                    break;
                case ConversationCleared:
                    _announced.Clear();
                    // The new engine id and the title go out together. An omitted
                    // title leaves the previous one on a client that merges session info.
                    SessionInfo("ConversationCleared", Title());
                    break;
                case HelpRequested help:
                    Report("help", "HelpRequested", HelpText.Format(help.PluginCommands),
                        writer => CrystalWire.Commands(writer, "plugins", help.PluginCommands));
                    break;
                case StatusReported status:
                    Report("status", "StatusReported", StatusText.Format(status.Status, status.Full), writer =>
                    {
                        writer.WriteBoolean("full", status.Full);
                        CrystalWire.Status(writer, "status", status.Status);
                    });
                    break;
                case StatsReported stats:
                    Report("stats", "StatsReported", StatsText.Format(stats.Report, stats.AllWorkspaces),
                        writer => CrystalWire.Stats(writer, "report", stats.Report, stats.AllWorkspaces));
                    break;
                case ToolsListed tools:
                    Report("tools", "ToolsListed", ToolListText.Format(tools.Report),
                        writer => CrystalWire.ToolCatalog(writer, "report", tools.Report));
                    break;
                case TodosListed todos:
                    Report("todos", "TodosListed", TodoList.Format(todos.Items),
                        writer => CrystalWire.Todos(writer, "items", todos.Items));
                    break;
                case DocumentWritten written:
                    Report("document", "DocumentWritten", written.Document.ToText(),
                        writer => CrystalWire.Document(writer, "document", written.Document));
                    break;
                case ModelsReported models:
                    Report("models", "ModelsReported", models.Text, writer =>
                    {
                        writer.WriteStartArray("models");
                        foreach (var entry in models.Models)
                        {
                            writer.WriteStartObject();
                            writer.WriteString("provider", entry.Provider.Value);
                            writer.WriteString("model", entry.Model);
                            writer.WriteBoolean("current", entry == models.Current);
                            writer.WriteEndObject();
                        }

                        writer.WriteEndArray();
                    });
                    break;
                case AccessReported access:
                    Report("access", "AccessReported", access.Listing.Format(),
                        writer => CrystalWire.Access(writer, access.Listing));
                    break;
                case NoteWritten note:
                    if (!_notices && note.Origin?.StartsWith("prompt-", StringComparison.Ordinal) == true)
                    {
                        Report("note", "NoteWritten", note.Text);
                    }
                    else
                    {
                        Notice("info", note.Text, null, "NoteWritten");
                    }
                    break;
                case ErrorWritten error:
                {
                    var text = error.Failure?.ToDisplayText() ?? error.Text;
                    if (_notices)
                    {
                        Notice("error", text, null, "ErrorWritten",
                            _extensions && error.Failure is { } noticeFailure
                                ? writer => WriteFailure(writer, noticeFailure)
                                : null);
                    }
                    else
                    {
                        Update("agent_message_chunk", "ErrorWritten", writer =>
                        {
                            TextContent(writer, text);
                            writer.WriteString("messageId", "error-" + Guid.NewGuid().ToString("N"));
                        }, _extensions && error.Failure is { } updateFailure
                            ? writer => WriteFailure(writer, updateFailure)
                            : null);
                    }

                    break;
                }
                default:
                    break;
            }
        }
    }

    /// <summary>
    /// A call the approval policy is about to ask about, announced before the
    /// permission request so the client already knows the call.
    /// </summary>
    public void EnsureAnnounced(ToolCall call)
    {
        lock (_gate)
        {
            Issue(call);
        }
    }

    /// <summary>A prompt block Bridge turned into a mention; sent only to a client with notices.</summary>
    public void Warn(string text)
    {
        lock (_gate)
        {
            Notice("warning", text, null, null);
        }
    }

    /// <summary>Title and time after the first user message and each turn.</summary>
    public void Saved(string sessionId, string title)
    {
        lock (_gate)
        {
            if (sessionId == _engineSessionId)
            {
                SessionInfo("TurnFinished", title);
            }
        }
    }

    /// <summary>The <c>configOptions</c> and <c>modes</c> fields of a session response.</summary>
    public void WriteConfiguration(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        lock (_gate)
        {
            var offered = Offered(_options);
            ConfigWire.Options(writer, "configOptions", offered, _booleans);
            ConfigWire.Modes(writer, offered);
        }
    }

    private IReadOnlyList<SessionOption> Offered(IReadOnlyList<SessionOption> options) =>
        _offered is null ? options : [.. options.Where(option => _offered.Contains(option.Id))];

    private void OptionsChanged(IReadOnlyList<SessionOption> options)
    {
        _options = options;
        var offered = Offered(options);
        Update("config_option_update", "SessionOptionsChanged", writer =>
            ConfigWire.Options(writer, "configOptions", offered, _booleans), PendingMeta);
        var mode = offered.FirstOrDefault(static option => option.Id == "mode")?.Current;
        if (mode is not null && mode != _mode)
        {
            _mode = mode;
            Update("current_mode_update", "SessionOptionsChanged", writer => writer.WriteString("currentModeId", mode));
        }
    }

    /// <summary>
    /// Options show the active values. A choice made during a turn is listed
    /// under <c>_meta.crystal.pending</c> until the next turn applies it, so
    /// the update is sent again when only that list changed.
    /// </summary>
    private void PendingChanged(SessionPendingSettings? pending)
    {
        var next = pending ?? SessionPendingSettings.None;
        if (next == _pending)
        {
            return;
        }

        _pending = next;
        Update("config_option_update", "ChromeChanged", writer =>
            ConfigWire.Options(writer, "configOptions", Offered(_options), _booleans), PendingMeta);
    }

    private void PendingMeta(Utf8JsonWriter writer) => CrystalWire.Pending(writer, "pending", _pending);

    /// <summary>
    /// The completable verbs. ACP names a command without the slash; the hint
    /// lists the first argument keys, and the full tree rides in <c>_meta</c>.
    /// </summary>
    private void Commands(IReadOnlyList<SlashCompletion> commands)
    {
        // Only built-in entries need Bridge capability filtering. Plugin extras
        // follow them and may intentionally override the same command name.
        var available = new List<SlashCompletion>();
        for (var index = 0; index < commands.Count; index++)
        {
            var command = commands[index];
            if (index >= SlashCatalog.BuiltIn.Count)
            {
                available.Add(command);
                continue;
            }

            var verb = SlashCatalog.BuiltIn[index].Verb;
            if (verb is SessionVerb.Edit or SessionVerb.Attach
                || (!_extensions && verb is SessionVerb.Btw or SessionVerb.Child))
            {
                continue;
            }

            if (!_forms && verb == SessionVerb.Resume)
            {
                command = command with { Help = "Resume by explicit session id; use /sessions to list ids." };
            }
            else if (!_forms && verb == SessionVerb.Child)
            {
                command = command with { Help = "Inspect by explicit child id; use _crystal/children/list to list ids." };
            }

            available.Add(command);
        }

        commands = available;
        Update("available_commands_update", "SlashCommandsChanged", writer =>
        {
            writer.WriteStartArray("availableCommands");
            foreach (var command in commands)
            {
                writer.WriteStartObject();
                writer.WriteString("name", command.Name);
                writer.WriteString("description", string.IsNullOrWhiteSpace(command.Help) ? command.Name : command.Help);
                if (command.ArgumentOptions.Count > 0)
                {
                    var keys = command.ArgumentOptions.Select(static argument => argument.Name).Take(6).ToArray();
                    writer.WriteStartObject("input");
                    writer.WriteString(
                        "hint",
                        string.Join(" | ", keys) + (command.ArgumentOptions.Count > keys.Length ? " | ..." : string.Empty));
                    writer.WriteEndObject();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }, crystal => CrystalWire.Commands(crystal, "arguments", commands));
    }

    private void Usage(UsageChanged usage)
    {
        if (usage.Usage is null)
        {
            return;
        }

        RememberContextWindow(usage.ContextWindow);
        Update("usage_update", "UsageChanged", writer =>
        {
            writer.WriteNumber("used", usage.Usage.TotalTokenCount);
            writer.WriteNumber("size", Math.Max(0, usage.ContextWindow));
        }, crystal =>
        {
            crystal.WriteBoolean("interim", usage.Interim);
            TurnWire.Usage(crystal, "usage", usage.Usage);
            TurnWire.Usage(crystal, "cumulativeUsage", usage.CumulativeUsage);
        });
    }

    // The "context" option exists only for models with several selectable windows,
    // so the window is tracked from chrome and usage events instead.
    private int CurrentContextWindow() => _contextWindow;

    private void RememberContextWindow(int window)
    {
        if (window > 0)
        {
            _contextWindow = window;
        }
    }

    /// <summary>
    /// A new conversation needs its own title even when it shares the
    /// previous topic. Workspace-only changes preserve the displayed title.
    /// </summary>
    private void ReportSessionInfo(SessionChrome chrome)
    {
        var titleChanged = chrome.SessionId != _engineSessionId || chrome.Topic != _reportedTopic;
        var workspaceChanged = chrome.WorkspaceRoot != _reportedWorkspace;
        _engineSessionId = chrome.SessionId;
        _reportedTopic = chrome.Topic;
        _reportedWorkspace = chrome.WorkspaceRoot;

        if (titleChanged || workspaceChanged)
        {
            SessionInfo("ChromeChanged", titleChanged ? Title() : null);
        }
    }

    private string Title() => _reportedTopic.Length > 0 ? _reportedTopic : _untitled(_engineSessionId);

    private void SessionInfo(string eventName, string? title)
    {
        var engineId = _engineSessionId;
        var workspace = _reportedWorkspace;
        Update("session_info_update", eventName, writer =>
        {
            if (title is not null)
            {
                writer.WriteString("title", title);
            }

            writer.WriteString("updatedAt", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }, crystal =>
        {
            JsonText.Optional(crystal, "engineSessionId", engineId.Length == 0 ? null : engineId);
            JsonText.Optional(crystal, "workspace", workspace);
        });
    }

    /// <summary>
    /// A report is agent message text from the engine's plain-text renderer,
    /// with the kind under <c>_meta.crystal.report</c>; <c>_crystal/report</c>
    /// carries the structured values.
    /// </summary>
    private void Report(string kind, string eventName, string text, Action<Utf8JsonWriter>? values = null)
    {
        var id = "report-" + (++_reports).ToString(CultureInfo.InvariantCulture);
        Update("agent_message_chunk", eventName, writer =>
        {
            TextContent(writer, text);
            writer.WriteString("messageId", id);
        }, crystal => crystal.WriteString("report", kind));
        if (values is not null)
        {
            _crystal("_crystal/report", writer =>
            {
                writer.WriteString("kind", kind);
                values(writer);
            });
        }
    }

    /// <summary>Plain agent text that is not conversation content, such as a sign-in link.</summary>
    public void Text(string text) => Report("note", "LoginShown", text);

    private void Chrome(SessionChrome chrome) =>
        _crystal("_crystal/chrome", writer => CrystalWire.Chrome(writer, "chrome", chrome));

    /// <summary>
    /// With <c>session.compaction</c>, ACP's compaction entity. Without it a
    /// shown summary becomes agent text, as the terminal prints it.
    /// </summary>
    private void CompactionStart(CompactionStarted started)
    {
        if (!_compaction)
        {
            return;
        }

        Update("compaction_update", "CompactionStarted", writer =>
        {
            writer.WriteString("compactionId", started.Id);
            writer.WriteString("status", "in_progress");
        }, crystal => crystal.WriteBoolean("manual", started.Manual));
    }

    private void CompactionEnd(CompactionFinished finished)
    {
        if (!_compaction)
        {
            if (finished.Shown && finished.Summary is { Length: > 0 } shown)
            {
                Update("agent_message_chunk", "CompactionFinished", writer =>
                {
                    TextContent(writer, shown);
                    writer.WriteString("messageId", finished.Id);
                });
            }

            return;
        }

        if (finished.Shown && finished.Summary is { Length: > 0 } summary)
        {
            Update("compaction_summary_chunk", "CompactionFinished", writer =>
            {
                writer.WriteString("compactionId", finished.Id);
                TextContent(writer, summary);
            });
        }

        // Pruning and an unchanged context are completed maintenance operations
        // in ACP; their distinct engine status is preserved only in _meta.
        Update("compaction_update", "CompactionFinished", writer =>
        {
            writer.WriteString("compactionId", finished.Id);
            writer.WriteString(
                "status",
                finished.Status is "unchanged" or "pruned" ? "completed" : finished.Status);
        }, crystal => crystal.WriteString("status", finished.Status));
    }

    /// <summary>
    /// The saved conversation in order: user and assistant text, readable
    /// reasoning, tool calls with their results, and each compaction summary.
    /// Opaque reasoning state is never sent.
    /// </summary>
    private void Replay(IReadOnlyList<ChatItem> items)
    {
        var replay = ++_replays;
        var message = 0;
        _announced.Clear();
        foreach (var item in items)
        {
            message++;
            var id = $"replay-{replay}-{message}";
            switch (item)
            {
                case ChatMessage failed when ErrorWritten.ArchivedTurnFailure(failed) is { } failure:
                    if (_notices)
                    {
                        Notice("error", failure.ToDisplayText(), null, "HistoryReplayed",
                            _extensions ? writer => WriteFailure(writer, failure) : null);
                    }
                    else
                    {
                        Update("agent_message_chunk", "HistoryReplayed", writer =>
                        {
                            TextContent(writer, failure.ToDisplayText());
                            writer.WriteString("messageId", id);
                        }, _extensions ? writer => WriteFailure(writer, failure) : null);
                    }

                    break;
                case ChatMessage summary when CompactionSelection.IsSummary(summary):
                    if (_compaction)
                    {
                        Update("compaction_update", "HistoryReplayed", writer =>
                        {
                            writer.WriteString("compactionId", id);
                            writer.WriteString("status", "completed");
                            writer.WriteStartArray("summary");
                            writer.WriteStartObject();
                            writer.WriteString("type", "text");
                            writer.WriteString("text", summary.Text);
                            writer.WriteEndObject();
                            writer.WriteEndArray();
                        });
                        break;
                    }

                    Update("agent_message_chunk", "HistoryReplayed", writer =>
                    {
                        TextContent(writer, summary.Text);
                        writer.WriteString("messageId", id);
                    }, crystal => crystal.WriteString("replay", "compaction"));
                    break;
                case ChatMessage { Role.Value: "user" } user:
                    UserReplay(SessionContent.FromMessage(user), id);
                    break;
                case ChatMessage { Role.Value: "assistant" } assistant when assistant.Text.Length > 0:
                    Update("agent_message_chunk", "HistoryReplayed", writer =>
                    {
                        TextContent(writer, AttachmentMarkerText.Display(assistant.Text));
                        writer.WriteString("messageId", id);
                    });
                    break;
                case ChatReasoningItem reasoning:
                    var text = ReasoningStreamText.Join(reasoning.Content);
                    if (text.Length > 0)
                    {
                        Update("agent_thought_chunk", "HistoryReplayed", writer =>
                        {
                            TextContent(writer, text);
                            writer.WriteString("messageId", id);
                        });
                    }

                    break;
                case ToolCall call:
                    _announced.Remove(call.CallId);
                    Issue(call, "HistoryReplayed");
                    break;
                case ToolResult result:
                    Result(result, "HistoryReplayed");
                    break;
                default:
                    break;
            }
        }
    }

    private void UserReplay(SessionContent content, string id)
    {
        foreach (var part in content.Parts)
        {
            Update("user_message_chunk", "HistoryReplayed", writer =>
            {
                WriteContentPart(writer, part);
                writer.WriteString("messageId", id);
            }, _extensions && part is SessionAttachmentPart attachment
                ? crystal => CrystalWire.AttachmentReference(crystal, attachment, draft: false)
                : null);
        }
    }

    private void WriteContentPart(Utf8JsonWriter writer, SessionContentPart part)
    {
        switch (part)
        {
            case SessionTextPart text:
                TextContent(writer, text.Text);
                break;
            case SessionAttachmentPart attachment:
                var media = _attachment(attachment.Kind, attachment.Number);
                if (media is { Data: { } data } inline)
                {
                    if (_extensions && data.Length > ResourceKinds.MaximumAttachmentBytes)
                    {
                        var name = inline.FileName ?? ResourceKinds.Word(attachment.Kind);
                        writer.WriteStartObject("content");
                        writer.WriteString("type", "resource_link");
                        writer.WriteString("name", name);
                        writer.WriteString("uri", AttachmentUri(attachment.Kind, attachment.Number, name));
                        writer.WriteString("mimeType", inline.MimeType);
                        writer.WriteNumber("size", data.Length);
                        writer.WriteEndObject();
                    }
                    else
                    {
                        WriteAttachment(writer, attachment.Kind, attachment.Number, inline.MimeType, inline.FileName, data);
                    }
                }
                else if (media is { Uri: { } uri } remote)
                {
                    writer.WriteStartObject("content");
                    writer.WriteString("type", "resource_link");
                    writer.WriteString("name", ResourceKinds.Title(attachment.Kind));
                    writer.WriteString("uri", uri.AbsoluteUri);
                    writer.WriteString("mimeType", remote.MimeType);
                    writer.WriteEndObject();
                }
                else
                {
                    TextContent(writer, ResourceKinds.Title(attachment.Kind) + " attachment unavailable.");
                }

                break;
        }
    }

    private static void WriteAttachment(
        Utf8JsonWriter writer, ResourceKind kind, int number, string mimeType, string? fileName, ReadOnlyMemory<byte> data)
    {
        writer.WriteStartObject("content");
        if (kind is ResourceKind.Image or ResourceKind.Audio)
        {
            writer.WriteString("type", ResourceKinds.Word(kind));
            writer.WriteString("mimeType", mimeType);
            writer.WriteBase64String("data", data.Span);
        }
        else
        {
            writer.WriteString("type", "resource");
            writer.WriteStartObject("resource");
            writer.WriteString("uri", AttachmentUri(kind, number, fileName ?? ResourceKinds.Word(kind)));
            writer.WriteString("mimeType", mimeType);
            writer.WriteBase64String("blob", data.Span);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
    }

    private static string AttachmentUri(ResourceKind kind, int number, string name) =>
        $"crystal-resource://attachment/{ResourceKinds.Word(kind)}/{number}/{Uri.EscapeDataString(name)}";

    private void Stream(ChatStreamEvent streamEvent, int? estimatedTokens)
    {
        void Progress(Utf8JsonWriter writer)
        {
            if (estimatedTokens is int count)
            {
                writer.WriteNumber("estimatedTokens", count);
            }
        }

        switch (streamEvent)
        {
            case ChatTextDelta text when text.Text.Length > 0:
                Update("agent_message_chunk", "StreamReceived", writer =>
                {
                    TextContent(writer, AttachmentMarkerText.Display(text.Text));
                    writer.WriteString("messageId", MessageId("agent", text.CandidateIndex));
                }, Progress);
                break;
            case ChatReasoningTextDelta reasoning when reasoning.Text.Length > 0:
                var thought = _thoughtText.Next(reasoning);
                Update("agent_thought_chunk", "StreamReceived", writer =>
                {
                    TextContent(writer, thought);
                    writer.WriteString("messageId", MessageId("thought", reasoning.CandidateIndex));
                }, Progress);
                break;
            case ChatToolCallDelta call:
                StreamingCall(call);
                break;
            default:
                // Opaque reasoning state never leaves; usage arrives as
                // UsageChanged; completion only closes the message id.
                break;
        }
    }

    private void StreamingCall(ChatToolCallDelta delta)
    {
        if (delta.CandidateIndex != 0)
        {
            return;
        }

        _streamingCalls.TryGetValue(delta.ItemIndex, out var known);
        var callId = (known ?? string.Empty) + delta.CallIdDelta;
        _streamingCalls[delta.ItemIndex] = callId;
        if (known is null && callId.Length > 0 && delta.NameDelta.Length > 0 && _announced.Add(callId))
        {
            var name = delta.NameDelta;
            Update("tool_call", "StreamReceived", writer =>
            {
                writer.WriteString("toolCallId", callId);
                writer.WriteString("title", ToolCallSummary.Text(name, string.Empty));
                writer.WriteString("kind", ToolCallWire.Kind(new ToolCall(callId, name, string.Empty, delta.InputKind)));
                writer.WriteString("status", "pending");
                writer.WriteString("name", name);
            });
        }
    }

    private void Issue(ToolCall call, string eventName = "ToolCallsIssued")
    {
        var known = !_announced.Add(call.CallId);
        var workspace = eventName == "HistoryReplayed" ? null : _workspace();
        Update(known ? "tool_call_update" : "tool_call", eventName, writer =>
        {
            writer.WriteString("toolCallId", call.CallId);
            writer.WriteString("name", call.Name);
            if (!known)
            {
                writer.WriteString("status", "pending");
            }

            ToolCallWire.Describe(writer, call, workspace);
        });
    }

    private void Result(ToolResult result, string eventName = "ToolResultsReceived")
    {
        if (!_announced.Contains(result.CallId))
        {
            return;
        }

        Update("tool_call_update", eventName, writer =>
        {
            writer.WriteString("toolCallId", result.CallId);
            ToolCallWire.Result(writer, result, WriteContentPart);
        });
        _announced.Remove(result.CallId);
    }

    private void Approval(ToolCall call, string? status, string eventName, Action<Utf8JsonWriter> approval)
    {
        if (!_announced.Contains(call.CallId))
        {
            Issue(call);
        }

        Update("tool_call_update", eventName, writer =>
        {
            writer.WriteString("toolCallId", call.CallId);
            JsonText.Optional(writer, "status", status);
        }, crystal =>
        {
            crystal.WriteStartObject("approval");
            approval(crystal);
            crystal.WriteEndObject();
        });
    }

    private void Plan(IReadOnlyList<TodoItem> items)
    {
        if (!_planOperations)
        {
            Update("plan", "TodosChanged", writer => PlanEntries(writer, items));
            return;
        }

        if (items.Count == 0)
        {
            if (_todoPlanVisible)
            {
                Update("plan_removed", "TodosChanged", writer => writer.WriteString("planId", TodoPlanId));
                _todoPlanVisible = false;
            }

            return;
        }

        _todoPlanVisible = true;
        Update("plan_update", "TodosChanged", writer =>
        {
            writer.WriteStartObject("plan");
            writer.WriteString("type", "items");
            writer.WriteString("planId", TodoPlanId);
            PlanEntries(writer, items);
            writer.WriteEndObject();
        });
    }

    private static void PlanEntries(Utf8JsonWriter writer, IReadOnlyList<TodoItem> items)
    {
        writer.WriteStartArray("entries");
        foreach (var item in items)
        {
            writer.WriteStartObject();
            writer.WriteString("content", item.Content);
            writer.WriteString("priority", "medium");
            writer.WriteString("status", item.Status switch
            {
                TodoStatus.Pending => "pending",
                TodoStatus.InProgress => "in_progress",
                _ => "completed"
            });
            writer.WriteStartObject("_meta");
            writer.WriteStartObject("crystal");
            writer.WriteString("id", item.Id);
            if (item.Status == TodoStatus.Cancelled)
            {
                writer.WriteString("status", "cancelled");
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>Notes and retries are notices; a client without notices does not get them.</summary>
    private void Notice(
        string severity,
        string title,
        string? description,
        string? eventName,
        Action<Utf8JsonWriter>? crystal = null)
    {
        if (!_notices || string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        Update("notice", eventName, writer =>
        {
            writer.WriteString("severity", severity);
            writer.WriteString("title", title);
            JsonText.Optional(writer, "description", description);
        }, crystal);
    }

    private static void WriteFailure(Utf8JsonWriter writer, TurnFailureDetails failure)
    {
        writer.WriteStartObject("failure");
        writer.WriteString("summary", failure.Summary);
        if (failure.HttpStatusCode is int statusCode)
        {
            writer.WriteNumber("httpStatusCode", statusCode);
        }

        JsonText.Optional(writer, "errorCode", failure.ErrorCode);
        writer.WriteString("message", failure.Message);
        JsonText.Optional(writer, "providerMessage", failure.ProviderMessage);
        writer.WriteEndObject();
    }

    private string MessageId(string kind, int candidate) =>
        $"{kind}-{_round}-{candidate}";

    private void Update(
        string kind,
        string? eventName,
        Action<Utf8JsonWriter> fields,
        Action<Utf8JsonWriter>? crystal = null)
    {
        _send(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("sessionUpdate", kind);
            fields(writer);
            if (eventName is null && crystal is null)
            {
                writer.WriteEndObject();
                return;
            }

            writer.WriteStartObject("_meta");
            writer.WriteStartObject("crystal");
            JsonText.Optional(writer, "event", eventName);
            crystal?.Invoke(writer);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndObject();
        });
    }

    private static void TextContent(Utf8JsonWriter writer, string text)
    {
        writer.WriteStartObject("content");
        writer.WriteString("type", "text");
        writer.WriteString("text", text);
        writer.WriteEndObject();
    }

    private static void Verdict(Utf8JsonWriter writer, string name, Engine.Approvals.ApprovalReviewVerdict? verdict)
    {
        if (verdict is null)
        {
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteString("outcome", verdict.Outcome);
        writer.WriteString("riskLevel", verdict.RiskLevel.Value);
        writer.WriteString("userAuthorization", verdict.UserAuthorization.Value);
        writer.WriteString("rationale", verdict.Rationale);
        writer.WriteEndObject();
    }
}
