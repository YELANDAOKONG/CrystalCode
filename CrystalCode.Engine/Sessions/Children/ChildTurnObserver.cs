using Crystal;
using Crystal.Chat;
using Crystal.Tools;

using CrystalCode.Engine.Compaction;
using CrystalCode.Engine.Configuration;
using CrystalCode.Engine.Events;
using CrystalCode.Engine.Home;
using CrystalCode.Engine.Sessions.Transcripts;
using CrystalCode.Engine.Tools.Todos;
using CrystalCode.Engine.Sessions.Interfaces;

namespace CrystalCode.Engine.Sessions.Children;

internal sealed class ChildTurnObserver(
    ChildSessionDocument initial,
    Guid invocation,
    bool nativeTools,
    TodoList todos,
    ChildSessionStore store,
    SessionEvents events,
    SessionUsage usage) : ITurnObserver
{
    private readonly int _baselineModelCalls = initial.ModelCalls;
    private readonly int _baselineToolCalls = initial.ToolCalls;
    private readonly TokenUsage? _baselineUsage = SessionMapper.ReadUsage(initial.CumulativeUsage);
    private readonly List<string> _notes = initial.Notes.ToList();
    private readonly UsageAccumulator _extraUsage = new();
    private int _extraModelCalls;
    private int _runModelCalls;
    private int _runToolCalls;
    private TokenUsage? _latestUsage = SessionMapper.ReadUsage(initial.Usage);

    public ChildSessionDocument Document { get; private set; } = initial;
    public Guid InvocationId => invocation;
    public string Origin { get; } = $"{initial.Agent} / {initial.Label} / {initial.Id}";
    public bool NativeToolsDisabled => !nativeTools;
    public IReadOnlyList<ChatItem>? Conversation { get; set; }
    public ContextAnchor? Anchor { get; private set; }
    public TokenUsage? UsageAfterCompaction { get; private set; } = SessionMapper.ReadUsage(initial.Usage);
    public int ContextWindow { get; set; }
    public object TurnIdentity { get; } = new();

    public TurnResult? Result { get; private set; }
    public int SummaryCalls => _extraModelCalls;

    public void Start()
    {
        Document = Document with { Status = "running", PromptClock = Document.PromptClock ?? DateTimeOffset.Now };
        PublishDocument();
    }

    public void BeginConversation(IReadOnlyList<ChatItem> items, IReadOnlyList<ChatItem> archive)
    {
        Conversation = items;
        Document = Document with
        {
            Items = TranscriptCodec.Write(items).ToArray(),
            Archive = TranscriptCodec.Write(archive).ToArray()
        };
        PublishDocument();
    }

    private void PublishDocument()
    {
        store.Set(Document);
        events.Publish(new ChildSessionChanged(Document, invocation));
    }

    public void SummaryStarted()
    {
        _extraModelCalls++;
        UpdateCallCounts(_runModelCalls, _runToolCalls);
    }

    public void RecordSummary(TokenUsage? summary)
    {
        _extraUsage.Add(summary);
        usage.RecordReasoning(summary?.ReasoningTokenCount);
    }

    public void Compacted()
    {
        UsageAfterCompaction = null;
        Anchor = null;
        Emit(new NoteWritten("Compacted child context"));
    }

    public void Completed(TurnResult result) => Result = result;

    public void Failed(Exception exception)
    {
        _notes.Add("Child execution failed.");
        Emit(new ErrorWritten(exception.Message));
    }

    public TokenUsage? Finish(IReadOnlyList<ChatItem> archive,
        IReadOnlyDictionary<int, ImageAttachment> images, bool cancelled)
    {
        var result = Result;
        var summary = _extraUsage.Build();
        if (result is not null)
        {
            var ledger = new SessionLedger();
            ledger.Restore(0, _baselineModelCalls, _baselineToolCalls, SessionMapper.ReadUsage(Document.Usage),
                SessionMapper.ReadUsage(Document.CumulativeUsage));
            ledger.Record(result);
            if (_extraModelCalls > 0)
            {
                ledger.RecordChildUsage(_extraModelCalls, 0, summary);
            }
            Document = Document with
            {
                Items = TranscriptCodec.Write(result.Transcript).ToArray(),
                Usage = SessionMapper.WriteUsage(_latestUsage ?? result.Usage),
                CumulativeUsage = SessionMapper.WriteUsage(ledger.CumulativeUsage),
                ModelCalls = ledger.ModelCalls, ToolCalls = ledger.ToolCalls
            };
            usage.RecordChild(result, _extraModelCalls, summary);
        }

        Document = Document with
        {
            Archive = TranscriptCodec.Write(archive).ToArray(), Notes = _notes.ToArray(),
            Todos = SessionMapper.WriteTodos(todos.Snapshot()).ToArray(),
            Attachments =
            [
                .. SessionMapper.WriteAttachments(images.Values),
                .. Document.Attachments.Where(attachment => attachment.Kind != ResourceKind.Image
                    || !images.ContainsKey(attachment.Number))
            ],
            Status = result?.StopReason.Value ?? (cancelled ? "interrupted" : "failed"),
            StopReason = result?.StopReason.Value
        };

        if (_extraModelCalls == 0)
        {
            return result?.AccumulatedUsage;
        }

        return result?.AccumulatedUsage is { } total && summary is not null
            ? SessionLedger.Add(total, summary) : null;
    }

    private void UpdateCallCounts(int modelCalls, int toolCalls)
    {
        _runModelCalls = modelCalls;
        _runToolCalls = toolCalls;
        Document = Document with
        {
            ModelCalls = checked(_baselineModelCalls + _runModelCalls + _extraModelCalls),
            ToolCalls = checked(_baselineToolCalls + _runToolCalls)
        };
        PublishDocument();
    }

    public void Emit(SessionEvent value)
    {
        if (value is ContextEstimated estimate)
        {
            _notes.Add($"Estimated context: ~{estimate.Tokens} tokens");
        }
        if (value is ErrorWritten error)
        {
            _notes.Add(error.Text);
        }
        if (value is RetryScheduled retry)
        {
            _notes.Add($"Retry {retry.Attempt.Attempt}: {retry.Attempt.Message}");
        }
        if (value is TodosChanged changed)
        {
            Document = Document with { Todos = SessionMapper.WriteTodos(changed.Items).ToArray() };
            store.Set(Document);
        }
        events.Publish(new ChildEventReceived(Document.Id, invocation, value));
    }

    public void OnStreamEvent(ChatStreamEvent streamEvent) => Emit(new StreamReceived(streamEvent));
    public void OnRetry(SessionRetryAttempt attempt) => Emit(new RetryScheduled(attempt));
    public void OnModelRoundStarted() => Emit(new ModelRoundStarted());
    public void OnModelRoundFinished(string reason, TokenUsage? usage) => Emit(new ModelRoundFinished(reason, usage));
    public void OnModelRoundClosed() => Emit(new ModelRoundClosed());
    public void OnToolCalls(IReadOnlyList<ToolCall> calls) => Emit(new ToolCallsIssued(calls));
    public void OnToolResults(IReadOnlyList<ToolResult> results)
    {
        Emit(new ToolResultsReceived(results));
        Emit(new TodosChanged(todos.Snapshot()));
    }
    public void OnContextEstimated(int tokens)
    {
        UsageAfterCompaction = null;
        Emit(new ContextEstimated(tokens));
    }

    public void OnContextAnchored(ContextAnchor anchor) => Anchor = anchor;

    public void OnCallCountsUpdated(int modelCalls, int toolCalls) => UpdateCallCounts(modelCalls, toolCalls);

    public void OnFault(string message) => Emit(new ErrorWritten(message));

    public void OnFault(Exception exception)
    {
        var failure = SessionRetry.DescribeFailure(exception);
        Emit(new ErrorWritten(failure.Summary) { Failure = failure });
    }

    public void OnUsageUpdated(TokenUsage? contextUsage, TokenUsage? turnCumulativeUsage = null)
    {
        // Mid-stream events can omit the last completed context size.
        if (contextUsage is not null)
        {
            _latestUsage = contextUsage;
            UsageAfterCompaction = contextUsage;
        }

        usage.UpdateChildUsage(invocation, turnCumulativeUsage);
        var cumulative = turnCumulativeUsage is null
            ? null : SessionLedger.Add(_baselineUsage, turnCumulativeUsage);
        Emit(new UsageChanged(_latestUsage, cumulative, ContextWindow, true));
    }

    public void OnReasoningUsed(long tokens)
    {
        usage.RecordReasoning(tokens);
        events.RecordReasoning(invocation, tokens);
    }
}
