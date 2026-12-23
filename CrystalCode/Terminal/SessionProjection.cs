using Crystal.Chat;

using CrystalCode.Display.Cards;
using CrystalCode.Display.Paint;
using CrystalCode.Display.Shell;
using CrystalCode.Engine.Approvals;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Events.Interfaces;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Prompts;
using CrystalCode.Engine.Sessions;
using CrystalCode.Engine.Sessions.Children;
using CrystalCode.Engine.Sessions.Transcripts;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Todos;
using CrystalCode.Terminal.Approvals;

namespace CrystalCode.Terminal;

/// <summary>
/// Projects session events onto the terminal shell.
/// </summary>
internal sealed class SessionProjection : ISessionObserver
{
    private readonly SessionRenderer _renderer;
    private readonly CrystalHome? _home;
    private string? _theme;
    private readonly object _projectionGate = new();
    private readonly List<(SessionEvent Event, DateTimeOffset At)> _parentEvents = [];
    private readonly Dictionary<string, ChildSessionDocument> _children = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ChildSessionChanged Change, DateTimeOffset Since)> _childChanges = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(SessionEvent Event, DateTimeOffset At)>> _childEvents = new(StringComparer.Ordinal);
    private string? _childFocus;
    private SessionChrome? _parentChrome;

    public SessionProjection(SessionRenderer renderer, CrystalHome? home = null)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        _renderer = renderer;
        _home = home;
    }

    private void Project(SessionEvent sessionEvent, bool replay = false)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        switch (sessionEvent)
        {
            case SessionStarted started:
                _renderer.SetContextDiagnostics(started.Chrome);
                _renderer.WriteHeader(
                    started.Chrome.Model,
                    started.Chrome.WorkspaceRoot,
                    started.Chrome.PlanMode,
                    started.Chrome.Approval,
                    started.Chrome.Thinking,
                    started.Chrome.PromptSet,
                    started.Chrome.ContextWindow,
                    started.Chrome.ServiceTier,
                    started.Chrome.Speed,
                    started.Chrome.Mode);
                _renderer.SetPending(PendingSettingsText.Summary(started.Chrome.Pending));
                _renderer.SetIdentity(started.Chrome.Provider, started.Chrome.SessionId, started.Chrome.Topic);
                _renderer.SetReviewers(started.Chrome.Reviewer, started.Chrome.ExtendedApproval);
                _renderer.ChildSessionsEnabled = started.Chrome.AgentsEnabled;
                break;
            case ChromeChanged changed:
                _renderer.SetContextDiagnostics(changed.Chrome);
                _renderer.SetChrome(
                    changed.Chrome.PlanMode,
                    changed.Chrome.Approval,
                    changed.Chrome.Thinking,
                    changed.Chrome.Model,
                    changed.Chrome.WorkspaceRoot,
                    changed.Chrome.PromptSet,
                    changed.Chrome.ContextWindow,
                    changed.Chrome.ServiceTier,
                    changed.Chrome.Speed,
                    changed.Chrome.Mode);
                _renderer.SetPending(PendingSettingsText.Summary(changed.Chrome.Pending));
                _renderer.SetIdentity(changed.Chrome.Provider, changed.Chrome.SessionId, changed.Chrome.Topic);
                _renderer.SetReviewers(changed.Chrome.Reviewer, changed.Chrome.ExtendedApproval);
                _renderer.ChildSessionsEnabled = changed.Chrome.AgentsEnabled;
                break;
            case PreferencesChanged preferences:
                ApplyPreferences(preferences.Preferences);
                break;
            case StatusFieldsChanged status:
                _renderer.SetPluginStatus(status.Fields);
                break;
            case SlashCommandsChanged commands:
                _renderer.SetSlashCommands(SlashOptionMap.From(commands.Commands));
                break;
            case PromptHistoryLoaded history:
                _renderer.SeedPromptHistory(history.Entries);
                break;
            case ModelsReported models:
                _renderer.WriteReport("/model", ModelsWidget.Create(models), models.Text);
                break;
            case AccessReported access:
                _renderer.WriteReport(
                    access.Listing.Workspace is null ? "/access default" : "/access",
                    AccessWidget.Create(access.Listing),
                    access.Listing.Format());
                break;
            case NoteWritten note when TryCompactionSummary(note.Text, out var summary):
                _renderer.WriteSummary(summary);
                break;
            case NoteWritten note:
                _renderer.WriteNote(note.Text);
                break;
            case ErrorWritten error:
                _renderer.WriteError(error.Failure?.ToDisplayText() ?? error.Text);
                break;
            case UserMessageSent user:
                var content = user.Content ?? SessionContent.Literal(user.Text);
                _renderer.WriteUser(ComposerContent.ToDraft(content));
                break;
            case UserMessageRecalled recalled:
                _renderer.RestoreRecalledMessage(recalled.Content ?? SessionContent.Literal(recalled.Text), restoreComposer: !replay);
                break;
            case ConversationCleared:
                _renderer.ResetView();
                break;
            case HistoryReplayed replayed:
                _renderer.WriteHistory(replayed.Items);
                break;
            case ImageHistoryInvalidated:
                _renderer.ForgetAttachments();
                break;
            case HelpRequested help:
                _renderer.WriteHelp(help.PluginCommands);
                break;
            case ToolsListed tools:
                _renderer.WriteReport(
                    "/tools",
                    ToolListWidget.Create(tools.Report),
                    ToolListText.Format(tools.Report));
                break;
            case TodosListed listed:
                _renderer.WriteReport(
                    "/todos",
                    TodoListWidget.Create(listed.Items),
                    TodoList.Format(listed.Items));
                break;
            case DocumentWritten written:
                _renderer.WriteReport(
                    written.Document.Title,
                    PluginDocumentWidget.Create(written.Document),
                    written.Document.ToText());
                break;
            case StatusReported status:
                _renderer.WriteStatus(status.Status, status.Full);
                break;
            case StatsReported stats:
                _renderer.ShowStatsPage(StatsPageWidget.Create(stats.Report, stats.AllWorkspaces));
                break;
            case SideQuestionSnapshot side:
                _renderer.ShowSideQuestion(side);
                break;
            case ContextEstimated estimated:
                _renderer.ShowContextEstimate(estimated.Tokens);
                break;
            case UsageChanged usage:
                _renderer.ContextWindow = usage.ContextWindow;
                if (usage.Interim)
                {
                    _renderer.ShowLiveUsage(usage.Usage, usage.CumulativeUsage);
                }
                else
                {
                    _renderer.ShowUsage(usage.Usage, usage.CumulativeUsage);
                }

                break;
            case ActivityChanged activity:
                _renderer.SetProgress(Caption(activity.Activity));
                break;
            case LoadingProgressed loading:
                if (!_renderer.TryAddStartupItem(ProgressText.Loading(loading.Kind, loading.Name)))
                {
                    _renderer.SetProgress(ProgressText.LoadingItem(loading.Kind, loading.Name));
                }

                break;
            case ApprovalPassed passed:
                // Completed children retain approval cards but have no active tool.
                if (!replay || _childFocus is null || ChildSessionFold.IsActive(_children[_childFocus]))
                {
                    _renderer.SetProgress(ProgressText.Running(passed.Call.Name));
                }
                _renderer.WriteApprovalPass(
                    ApprovalCard.PassWidget(
                        passed.Call,
                        passed.Classification,
                        passed.Reason,
                        passed.Review,
                        passed.ExtendedReview),
                    passed.Reason.IsReview, passed.Call.CallId);
                break;
            case ApprovalReviewing reviewing:
                _renderer.SetProgress(reviewing.Stage == ApprovalReviewStage.Extended
                    ? ProgressText.ExtendedReviewing
                    : ProgressText.Reviewing);
                break;
            case QueueChanged queue:
                _renderer.SetQueue(queue.Content);
                break;
            case BashPreviewChanged:
                _renderer.InvalidateBash();
                break;
            case TodosChanged todos:
                _renderer.SetTodos(
                    [
                        .. todos.Items.Select(static todo => new TodoBarItem(
                            TodoList.StatusMark(todo.Status),
                            todo.Content))
                    ]);
                break;
            case TurnStarted:
                _renderer.BeginTurn();
                break;
            case StreamReceived stream:
                _renderer.OnStreamEvent(stream.StreamEvent, stream.EstimatedTokens);
                break;
            case RetryScheduled retry:
                _renderer.OnRetry(retry.Attempt);
                break;
            case ModelRoundClosed:
                _renderer.OnModelRoundClosed();
                break;
            case ToolCallsIssued calls:
                _renderer.OnToolCalls(calls.Calls);
                break;
            case ToolResultsReceived results:
                _renderer.OnToolResults(results.Results);
                break;
            case TurnFinished finished:
                _renderer.WriteTurnFooter(
                    finished.Result,
                    finished.Usage,
                    finished.CumulativeUsage,
                    finished.ContextWindow);
                break;
            default:
                break;
        }
    }

    private void ApplyPreferences(SessionPreferences preferences)
    {
        _renderer.ShowEstimatedTokens = preferences.EstimatedTokens;
        _renderer.SetTodoBar(preferences.TodoBar, preferences.TodoBarRows);
        _renderer.VerboseTools = preferences.VerboseTools;
        _renderer.VerboseCommands = preferences.VerboseCommands;
        _renderer.VerboseResults = preferences.VerboseResults;
        _renderer.VerboseCalls = preferences.VerboseCalls;
        _renderer.VerboseApprovals = preferences.VerboseApprovals;
        _renderer.VerboseReview = preferences.VerboseReview;
        _renderer.VerboseThinking = preferences.VerboseThinking;
        _renderer.SetStatusLine(
            preferences.StatusLineEnabled,
            preferences.StatusLineFields,
            preferences.StatusLineRules,
            preferences.StatusLineDrop,
            preferences.StatusLineTitleCase);
        _renderer.SetApprovalColors(preferences.ApprovalColors);
        ApplyTheme(preferences.Theme);
    }

    private void ApplyTheme(string name)
    {
        if (_home is null || name == _theme)
        {
            return;
        }

        if (ReloadTheme(name) is { } error)
        {
            _renderer.WriteError(error);
        }
    }

    internal string? ReloadTheme(string name)
    {
        lock (_projectionGate)
        {
            if (_home is null)
            {
                return "Theme reload unavailable.";
            }

            if (!ThemeApplier.TryApply(_home, name, out var error))
            {
                return "Theme not applied  " + error;
            }

            _theme = name;
            _renderer.RepaintTheme();
            return null;
        }
    }

    private static bool TryCompactionSummary(string text, out string body)
    {
        if (!text.StartsWith(CompactionPrompt.Marker, StringComparison.Ordinal))
        {
            body = string.Empty;
            return false;
        }

        body = text[CompactionPrompt.Marker.Length..].TrimStart('\r', '\n').Trim();
        return body.Length > 0;
    }

    private static string Caption(SessionActivity activity) =>
        activity switch
        {
            SessionActivity.LoadingTools => ProgressText.LoadingTools,
            SessionActivity.LoadingPlugins => ProgressText.LoadingPlugins,
            SessionActivity.Compacting => ProgressText.Compacting,
            SessionActivity.NamingTopic => ProgressText.NamingTopic,
            SessionActivity.WaitingForModel => ProgressText.WaitingForModel,
            SessionActivity.Uploading => ProgressText.Uploading,
            SessionActivity.CheckingObjective => ProgressText.CheckingObjective,
            SessionActivity.WaitingForTask => ProgressText.WaitingForTask,
            _ => string.Empty
        };

    public void OnEvent(SessionEvent sessionEvent)
    {
        lock (_projectionGate)
        {
            // Pursue and session cache totals belong to the parent even while a child transcript has focus.
            switch (sessionEvent)
            {
                case PursueChanged changed:
                    _renderer.SetPursue(changed.Pursue);
                    return;
                case SessionStarted started:
                    _renderer.SetSessionDetails(started.Chrome);
                    break;
                case ChromeChanged chrome:
                    _renderer.SetSessionDetails(chrome.Chrome);
                    break;
                case CacheUsageChanged cache:
                    _renderer.SetCacheUsage(cache.Usage, cache.LastMainRequest);
                    return;
                case BackgroundTaskChanged task:
                    _renderer.OnBackgroundTaskChanged(task.Task);
                    return;
                case TurnBudgetChanged budget:
                    _renderer.SetTurnBudget(budget);
                    return;
                case AttachmentUploadsChanged uploads:
                    _renderer.SetAttachmentUploads(uploads);
                    return;
                case ModelRoundStarted:
                    _renderer.SetAttachmentUploads(null);
                    break;
                case ActivityChanged activity:
                    _renderer.SetPursueProgress(Caption(activity.Activity));
                    break;
                case ApprovalReviewing reviewing:
                    _renderer.SetPursueProgress(reviewing.Stage == ApprovalReviewStage.Extended
                        ? ProgressText.ExtendedReviewing : ProgressText.Reviewing);
                    break;
                case ApprovalPassed passed:
                    _renderer.SetPursueProgress(ProgressText.Running(passed.Call.Name));
                    break;
                case StreamReceived { StreamEvent: ChatTextDelta { Text.Length: > 0 } }:
                    _renderer.SetPursueProgress(ProgressText.Writing);
                    break;
                case StreamReceived { StreamEvent: ChatReasoningTextDelta { Text.Length: > 0 } }:
                    _renderer.SetPursueProgress(ProgressText.Thinking);
                    break;
                case ToolCallsIssued { Calls.Count: > 0 } calls:
                    _renderer.SetPursueProgress(ProgressText.Running(calls.Calls[0].Name));
                    break;
                case ToolResultsReceived:
                    _renderer.SetPursueProgress(ProgressText.WaitingForModel);
                    break;
                case RetryScheduled retry:
                    _renderer.SetPursueRetry(retry.Attempt);
                    break;
                case TurnFinished:
                    _renderer.SetPursueProgress(string.Empty);
                    break;
                case ErrorWritten error:
                    _renderer.ShowPursueError(error.Text);
                    break;
                case ConversationCleared:
                case HistoryReplayed:
                    _renderer.ResetPursue();
                    _renderer.SetCacheUsage(null, null);
                    _renderer.SetAttachmentUploads(null);
                    break;
                default:
                    break;
            }

            if (sessionEvent is ActivityChanged changedActivity)
            {
                // Submission is held in every view, including a child view.
                _renderer.HoldSubmission = changedActivity.Activity
                    is SessionActivity.LoadingTools or SessionActivity.LoadingPlugins;
            }

            switch (sessionEvent)
            {
                case ChildSessionChanged changed:
                    // Inspection publishes the stored snapshot before requesting focus.
                    if (changed.InvocationId == Guid.Empty
                        && _childChanges.TryGetValue(changed.Child.Id, out var stored)
                        && stored.Change.Child == changed.Child)
                    {
                        return;
                    }
                    // Todos also change between count notifications and are already folded from live events.
                    _childChanges.TryGetValue(changed.Child.Id, out var prior);
                    var previous = prior.Change;
                    var countsOnly = previous is not null
                        && changed.InvocationId != Guid.Empty
                        && previous.InvocationId == changed.InvocationId
                        && previous.Child.Status == "running"
                        && previous.Child == changed.Child with
                        {
                            ModelCalls = previous.Child.ModelCalls,
                            ToolCalls = previous.Child.ToolCalls,
                            Todos = previous.Child.Todos
                        };
                    var since = previous?.Child.Status == changed.Child.Status && previous?.InvocationId == changed.InvocationId
                        ? prior.Since
                        : DateTimeOffset.UtcNow;
                    _childChanges[changed.Child.Id] = (changed, since);
                    var updated = changed.Child;
                    if (ChildSessionFold.IsActive(updated)
                        && _childEvents.TryGetValue(updated.Id, out var liveEvents))
                    {
                        foreach (var value in liveEvents)
                        {
                            updated = ChildSessionFold.Apply(updated, value.Event);
                        }
                    }
                    _children[updated.Id] = updated;
                    if (!ChildSessionFold.IsActive(changed.Child))
                    {
                        if (_childEvents.TryGetValue(changed.Child.Id, out var completedEvents))
                        {
                            completedEvents.RemoveAll(item => item.Event is not ApprovalPassed);
                        }
                    }
                    if (_childFocus == changed.Child.Id && !countsOnly)
                    {
                        SwitchView(changed.Child.Id);
                    }
                    else
                    {
                        _renderer.SetChildSessions(_children.Values.ToArray(), _childFocus);
                    }
                    return;
                case ChildEventReceived child:
                    if (_children.TryGetValue(child.ChildSessionId, out var snapshot)
                        && child.Event is UsageChanged or TodosChanged)
                    {
                        _children[child.ChildSessionId] = ChildSessionFold.Apply(snapshot, child.Event);
                        _renderer.SetChildSessions(_children.Values.ToArray(), _childFocus, repaint: false);
                    }
                    if (!_childEvents.TryGetValue(child.ChildSessionId, out var events))
                    {
                        events = [];
                        _childEvents[child.ChildSessionId] = events;
                    }
                    events.Add((child.Event, DateTimeOffset.UtcNow));
                    if (_childFocus == child.ChildSessionId)
                    {
                        Project(child.Event);
                    }
                    return;
                case ChildViewRequested view:
                    if (_childFocus != view.ChildSessionId)
                    {
                        SwitchView(view.ChildSessionId);
                    }
                    return;
                case StatsReported:
                case SideQuestionSnapshot:
                case PreferencesChanged:
                case SlashCommandsChanged:
                case QueueChanged:
                case PromptHistoryLoaded:
                case ImageHistoryInvalidated:
                case StatusFieldsChanged:
                case LoadingProgressed:
                    // Shared surface state is applied once; replay must not restore old input or reopen panels.
                    Project(sessionEvent);
                    return;
                case SessionStarted started:
                    _parentChrome = started.Chrome;
                    _renderer.ChildSessionsEnabled = started.Chrome.AgentsEnabled;
                    break;
                case ChromeChanged chrome:
                    _parentChrome = chrome.Chrome;
                    _renderer.ChildSessionsEnabled = chrome.Chrome.AgentsEnabled;
                    if (!chrome.Chrome.AgentsEnabled)
                    {
                        _children.Clear();
                        _childChanges.Clear();
                        _childEvents.Clear();
                        _renderer.SetChildSessions([], null, repaint: _childFocus is null);
                    }
                    break;
                case ConversationCleared:
                    _childFocus = null;
                    _renderer.ChildViewActive = false;
                    _children.Clear();
                    _childChanges.Clear();
                    _renderer.SetChildSessions([], null);
                    _childEvents.Clear();
                    _parentEvents.Clear();
                    break;
                case HistoryReplayed:
                    _childFocus = null;
                    _renderer.ChildViewActive = false;
                    _children.Clear();
                    _childChanges.Clear();
                    _childEvents.Clear();
                    _renderer.SetChildSessions([], null);
                    _parentEvents.Clear();
                    break;
                default:
                    break;
            }

            _parentEvents.Add((sessionEvent, DateTimeOffset.UtcNow));
            if (!_renderer.ChildSessionsEnabled && _childFocus is not null)
            {
                SwitchView(null);
                return;
            }
            if (_childFocus is null)
            {
                Project(sessionEvent);
            }
        }
    }

    internal bool ReturnToParent()
    {
        lock (_projectionGate)
        {
            if (_childFocus is null || _renderer.OverlayVisible)
            {
                return false;
            }
            SwitchView(null);
            return true;
        }
    }

    internal void DisableAgents()
    {
        lock (_projectionGate)
        {
            _childFocus = null;
            _children.Clear();
            _childChanges.Clear();
            _childEvents.Clear();
            SwitchView(null);
        }
    }

    private void SwitchView(string? id)
    {
        _childFocus = id;
        _renderer.RebuildView(() => ReplayView(id));
    }

    private void Replay(SessionEvent item, DateTimeOffset at)
    {
        _renderer.ReplayTime = at;
        Project(item, replay: true);
    }

    private void ReplayView(string? id)
    {
        _renderer.SetChildSessions(_children.Values.ToArray(), id, repaint: false);
        if (id is not null)
        {
            ShowChild(id);
            return;
        }
        if (_parentChrome is not null)
        {
            Project(new ChromeChanged(_parentChrome));
        }
        foreach (var item in _parentEvents)
        {
            Replay(item.Event, item.At);
        }
    }

    private void ShowChild(string id)
    {
        if (!_children.TryGetValue(id, out var child) || _parentChrome is null)
        {
            return;
        }
        _renderer.WriteHistory(TranscriptCodec.Read(child.Archive.ToList()));
        var model = child.Model;
        Project(new ChromeChanged(_parentChrome with
        {
            Model = model.Model ?? "Unknown", Thinking = model.Thinking ?? "default", ContextWindow = model.Context ?? 0,
            ServiceTier = model.Tier ?? string.Empty, Speed = model.Speed ?? string.Empty,
            TokenEstimator = null, TokenEstimatorFallback = false, TokenEstimatorFallbackFrom = null,
            TokenEstimatorNextLaunch = null, CompactionLimit = 0
        }));
        _renderer.ReplayTime = _childChanges[id].Since;
        if (child.Status == "running")
        {
            _renderer.BeginTurn();
        }
        _renderer.SetProgress(ChildSessionFold.IsActive(child) ? child.Status : string.Empty);
        _renderer.SetTodos(
            [
                .. ChildSessionFold.Todos(child).Select(static todo => new TodoBarItem(
                    TodoList.StatusMark(todo.Status),
                    todo.Content))
            ]);
        _renderer.WriteChildNotes(child.Notes);
        Project(new UsageChanged(ChildSessionFold.Usage(child.Usage), ChildSessionFold.Usage(child.CumulativeUsage), model.Context ?? 0, false));
        if (_childEvents.TryGetValue(id, out var events))
        {
            foreach (var item in events)
            {
                Replay(item.Event, item.At);
            }
        }
    }
}
