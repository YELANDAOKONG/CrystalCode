using System.Text;

using Crystal;
using Crystal.Chat;
using Crystal.Reasoning;
using Crystal.Tools;

using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions.Pursue;
using CrystalCode.Engine.Sessions.Children;
using CrystalCode.Engine.Tools;
using CrystalCode.Engine.Tools.Todos;

namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Front-end-neutral reducer over <see cref="SessionEvent"/>. A front end that
/// must redraw a session at any time, such as a reconnecting remote client,
/// applies every event here and reads <see cref="Snapshot"/>. Not thread
/// safe: the caller serializes <see cref="Apply"/> and <see cref="Snapshot"/>.
/// Reports addressed to one client (help, status, stats, tool lists, notes,
/// and errors) are not session state and are not kept. Approval passes and
/// compaction summaries are kept whatever the operator's display settings
/// are; those settings decide only what a front end draws.
/// </summary>
public sealed class SessionState(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private long? _turnStart;
    private int _turnTools;

    public TimeSpan? LastTurnElapsed { get; private set; }

    private readonly List<ChatItem> _conversation = [];
    private readonly List<ApprovalPassed> _approvals = [];
    private readonly Dictionary<string, ChildSessionDocument> _children = new(StringComparer.Ordinal);
    private SessionChrome? _chrome;
    private SessionPreferences? _preferences;
    private IReadOnlyList<SlashCompletion> _commands = [];
    private IReadOnlyList<string> _history = [];
    private IReadOnlyList<SessionContent> _queueContent = [];
    private IReadOnlyList<TodoItem> _todos = [];
    private PursueState? _pursue;
    private IReadOnlyList<StatusFieldValue> _statusFields = [];
    private SideQuestionSnapshot _side = SideQuestionSnapshot.Empty;
    private SessionActivity _activity = SessionActivity.Idle;
    private TokenUsage? _usage;
    private TokenUsage? _cumulative;
    public SessionStatistics? Statistics { get; private set; }

    private SessionCacheUsage? _lastRequestCache;
    private SessionCacheUsage? _cacheUsage;
    private int _contextWindow;
    private int? _estimate;
    private bool _turnActive;
    private TurnFinished? _lastTurn;
    private RoundBuffer? _round;

    public void Apply(SessionEvent sessionEvent)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        switch (sessionEvent)
        {
            case SessionStarted started:
                _chrome = started.Chrome;
                _contextWindow = started.Chrome.ContextWindow;
                break;
            case ChromeChanged changed:
                if (_chrome?.SessionId != changed.Chrome.SessionId)
                {
                    _usage = null;
                    _cumulative = null;
                    _estimate = null;
                    _lastRequestCache = null;
                    _cacheUsage = null;
                }
                _chrome = changed.Chrome;
                _contextWindow = changed.Chrome.ContextWindow;
                if (!changed.Chrome.AgentsEnabled)
                {
                    _children.Clear();
                }

                break;
            case PreferencesChanged preferences:
                _preferences = preferences.Preferences;
                break;
            case SlashCommandsChanged commands:
                _commands = commands.Commands;
                break;
            case PromptHistoryLoaded history:
                _history = history.Entries;
                break;
            case ImageHistoryInvalidated:
                // The terminal composer drops the same entries.
                _history = [.. _history.Where(static entry => !entry.Contains(AttachmentMarkerText.Prefix))];
                break;
            case ApprovalPassed passed:
                _approvals.Add(passed);
                break;
            case CompactionFinished { Summary: { Length: > 0 } summary }:
                // The archive keeps the summary, so resume and fork replay show it.
                _conversation.Add(new ChatMessage(ChatRole.System, summary));
                break;
            case ErrorWritten { TurnFailure: true } error:
                _turnActive = false;
                CommitRound();
                _conversation.Add(error.ToArchiveMessage());
                break;
            case StatusFieldsChanged fields:
                _statusFields = fields.Fields;
                break;
            case ActivityChanged activity:
                _activity = activity.Activity;
                break;
            case QueueChanged queue:
                _queueContent = queue.Content;
                break;
            case TodosChanged todos:
                _todos = todos.Items;
                break;
            case PursueChanged pursue:
                _pursue = pursue.Pursue;
                break;
            case SideQuestionSnapshot side:
                _side = side;
                break;
            case UsageChanged usage:
                _usage = usage.Usage;
                _cumulative = usage.CumulativeUsage;
                _contextWindow = usage.ContextWindow;
                if (!usage.Interim)
                {
                    _estimate = null;
                }

                break;
            case ContextEstimated estimated:
                _estimate = estimated.Tokens;
                break;
            case CacheUsageChanged cache:
                _cacheUsage = cache.Usage;
                _lastRequestCache = cache.LastMainRequest;
                break;
            case UserMessageSent sent:
                _conversation.Add((sent.Content ?? SessionContent.Legacy(sent.Text)).ToMessage(ChatRole.User));
                break;
            case UserMessageRecalled recalled:
                RemoveRecalled(recalled.Content ?? SessionContent.Legacy(recalled.Text));
                break;
            case TurnStarted:
                _turnStart = _time.GetTimestamp();
                _turnTools = 0;
                _turnActive = true;
                _round = new RoundBuffer();
                break;
            case StreamReceived stream:
                (_round ??= new RoundBuffer()).Apply(stream.StreamEvent);
                break;
            case RetryScheduled:
                _round = (_round ?? new RoundBuffer()).Retry();
                break;
            case ModelRoundClosed:
                CommitRound();
                break;
            case ToolCallsIssued calls:
                AddCalls(calls.Calls);
                break;
            case ToolResultsReceived results:
                if (_turnActive)
                {
                    _turnTools += results.Results.Count;
                }

                _conversation.AddRange(results.Results);
                break;
            case TurnFinished finished:
                LastTurnElapsed = _turnStart is { } start ? _time.GetElapsedTime(start) : null;
                _turnStart = null;
                _turnActive = false;
                _activity = SessionActivity.Idle;
                CommitRound();
                _lastTurn = finished;
                _usage = finished.Usage;
                _cumulative = finished.CumulativeUsage;
                _contextWindow = finished.ContextWindow;
                _estimate = null;
                break;
            case ConversationCleared:
            case HistoryReplayed:
                _turnActive = false;
                _turnStart = null;
                LastTurnElapsed = null;
                _conversation.Clear();
                _approvals.Clear();
                _children.Clear();
                _cacheUsage = null;
                _lastRequestCache = null;
                _round = null;
                _lastTurn = null;
                if (sessionEvent is HistoryReplayed replayed)
                {
                    _conversation.AddRange(replayed.Items);
                }

                break;
            case ChildSessionChanged changed:
                _children[changed.Child.Id] = _children.TryGetValue(changed.Child.Id, out var known)
                    && ChildSessionFold.IsActive(changed.Child)
                    ? changed.Child with { Usage = known.Usage, CumulativeUsage = known.CumulativeUsage, Todos = known.Todos }
                    : changed.Child;
                break;
            case ChildEventReceived child when _children.TryGetValue(child.ChildSessionId, out var snapshot):
                _children[child.ChildSessionId] = ChildSessionFold.Apply(snapshot, child.Event);
                break;
            default:
                break;
        }

        if (_chrome is { } chrome && sessionEvent is SessionStarted or ChromeChanged or UsageChanged
            or ContextEstimated or CacheUsageChanged or TurnFinished or ConversationCleared or HistoryReplayed)
        {
            var next = new SessionStatistics(chrome.SessionId, chrome.StartedUtc, chrome.UserTurns,
                chrome.ModelCalls, chrome.ToolCalls, _contextWindow, _estimate, _usage, _cumulative,
                chrome.ReportedReasoningTokens, _lastRequestCache, _cacheUsage, chrome.Metrics);
            if (next != Statistics)
            {
                Statistics = next;
            }
        }
    }

    public SessionSnapshot Snapshot() =>
        new(
            _chrome,
            _preferences,
            _commands,
            _history,
            [.. _conversation],
            _round?.ToLive(),
            _turnActive,
            _activity,
            _queueContent,
            _todos,
            _statusFields,
            _usage,
            _cumulative,
            _contextWindow,
            _estimate,
            _side,
            [.. _children.Values],
            _lastTurn,
            [.. _approvals],
            _pursue,
            _cacheUsage)
        {
            Statistics = Statistics,
            TurnElapsed = _turnActive && _turnStart is { } start ? _time.GetElapsedTime(start) : null,
            TurnToolCalls = _turnActive ? _turnTools : 0,
            LastTurnElapsed = LastTurnElapsed
        };

    private void CommitRound()
    {
        if (_round is null)
        {
            return;
        }

        _conversation.AddRange(_round.CommittedItems());
        _round = _turnActive ? new RoundBuffer() : null;
    }

    /// <summary>
    /// The round already committed the streamed calls; issued calls carry the
    /// final arguments, so they replace the streamed copies.
    /// </summary>
    private void AddCalls(IReadOnlyList<ToolCall> calls)
    {
        var ids = calls.Select(static call => call.CallId).ToHashSet(StringComparer.Ordinal);
        _conversation.RemoveAll(item => item is ToolCall call && ids.Contains(call.CallId));
        _conversation.AddRange(calls);
    }

    private void RemoveRecalled(SessionContent content)
    {
        var index = _conversation.FindLastIndex(item =>
            item is ChatMessage message
            && message.Role == ChatRole.User
            && SessionContent.FromMessage(message).Parts.SequenceEqual(content.Parts));
        if (index >= 0)
        {
            _conversation.RemoveAt(index);
        }
    }

    private sealed class RoundBuffer
    {
        private readonly StringBuilder _text = new();
        private readonly StringBuilder _reasoning = new();
        private readonly ReasoningStreamText _reasoningText = new();
        private readonly SortedDictionary<int, CallBuffer> _calls = [];
        private int _retries;

        public void Apply(ChatStreamEvent streamEvent)
        {
            switch (streamEvent)
            {
                case ChatTextDelta text when text.CandidateIndex == 0:
                    _text.Append(text.Text);
                    break;
                case ChatReasoningTextDelta reasoning when reasoning.CandidateIndex == 0:
                    _reasoning.Append(_reasoningText.Next(reasoning));
                    break;
                case ChatToolCallDelta call when call.CandidateIndex == 0:
                    if (!_calls.TryGetValue(call.ItemIndex, out var buffer))
                    {
                        buffer = new CallBuffer(call.InputKind);
                        _calls[call.ItemIndex] = buffer;
                    }

                    buffer.Append(call);
                    break;
                default:
                    break;
            }
        }

        public RoundBuffer Retry() => new() { _retries = _retries + 1 };

        public LiveRound ToLive() =>
            new(_text.ToString(), _reasoning.ToString(), [.. Calls()], _retries);

        public IEnumerable<ChatItem> CommittedItems()
        {
            if (_reasoning.Length > 0)
            {
                yield return new ChatReasoningItem(new ReasoningContent(
                    [new ReasoningText(_reasoning.ToString(), ReasoningTextKind.Trace)]));
            }

            if (_text.Length > 0)
            {
                yield return new ChatMessage(ChatRole.Assistant, _text.ToString());
            }

            foreach (var call in Calls())
            {
                yield return call;
            }
        }

        private IEnumerable<ToolCall> Calls() =>
            _calls.Values
                .Where(static call => call.Id.Length > 0 && call.Name.Length > 0)
                .Select(static call => new ToolCall(call.Id, call.Name, call.Arguments, call.Kind));
    }

    private sealed class CallBuffer(ToolInputKind kind)
    {
        private readonly StringBuilder _id = new();
        private readonly StringBuilder _name = new();
        private readonly StringBuilder _arguments = new();

        public ToolInputKind Kind { get; } = kind;

        public string Id => _id.ToString();

        public string Name => _name.ToString();

        public string Arguments => _arguments.ToString();

        public void Append(ChatToolCallDelta delta)
        {
            _id.Append(delta.CallIdDelta);
            _name.Append(delta.NameDelta);
            _arguments.Append(delta.ArgumentsDelta);
        }
    }
}
