using System.Text;

using Crystal.Chat;

using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Sessions;

internal sealed class SideQuestionThread
{
    public event EventHandler<SideQuestionSnapshot>? Changed;

    private readonly object _sideGate = new();
    private readonly List<SideExchange> _sideExchanges = [];
    private CancellationTokenSource? _sideSource;
    private Task? _sideTask;
    private long _sideGeneration;
    private bool _sideRunning;
    private string? _sidePending;
    private string _sideLive = string.Empty;
    private string? _sideFailure;
    private bool _sideThinking;
    private readonly object _publishGate = new();
    private long _version;
    private long _published;

    public Task Completion
    {
        get
        {
            lock (_sideGate)
            {
                return _sideTask ?? Task.CompletedTask;
            }
        }
    }

    public void Track(Task task)
    {
        lock (_sideGate)
        {
            _sideTask = task;
        }
    }

    public SideQuestionTurn Begin(string question)
    {
        SideQuestionTurn turn;
        SideQuestionSnapshot snapshot;
        long version;
        lock (_sideGate)
        {
            _sideSource?.Cancel();
            _sideSource?.Dispose();
            _sideSource = new CancellationTokenSource();
            _sidePending = question;
            _sideLive = string.Empty;
            _sideFailure = null;
            _sideThinking = false;
            _sideRunning = true;
            turn = new SideQuestionTurn(++_sideGeneration, question, [.. _sideExchanges], _sideSource.Token);
            snapshot = CaptureSide(announce: true, out version);
        }

        Publish(snapshot, version);
        return turn;
    }

    public bool TryShow()
    {
        SideQuestionSnapshot snapshot;
        long version;
        lock (_sideGate)
        {
            if (!Occupied())
            {
                return false;
            }

            snapshot = CaptureSide(announce: true, out version);
        }

        Publish(snapshot, version);
        return true;
    }

    public bool TryCancel()
    {
        lock (_sideGate)
        {
            if (!_sideRunning || _sideSource is null)
            {
                return false;
            }

            _sideSource.Cancel();
            return true;
        }
    }

    public async Task<ChatResponse?> StreamAsync(
        SideQuestionTurn turn,
        IStreamingChatClient client,
        ChatRequest request)
    {
        var generation = turn.Generation;
        var cancellationToken = turn.CancellationToken;
        var assembler = new ChatStreamAssembler();
        var live = new StringBuilder();
        await foreach (var streamEvent in client.StreamAsync(request, cancellationToken))
        {
            if (streamEvent is ChatReasoningTextDelta reasoningDelta && reasoningDelta.Text.Length > 0)
            {
                NoteSideThinking(generation);
            }
            else if (streamEvent is ChatTextDelta text)
            {
                live.Append(text.Text);
                NoteSideLive(generation, live.ToString());
            }

            assembler.Apply(streamEvent);
        }

        ChatResponse response;
        try
        {
            response = assembler.ToResponse();
        }
        catch (InvalidOperationException)
        {
            FailSide(generation, SideQuestion.NoAnswer);
            return null;
        }

        return response;
    }

    public void Complete(SideQuestionTurn turn, ChatResponse response)
    {
        if (!SideQuestion.TryReadAnswer(response, out var answer, out var ignoredToolCall))
        {
            FailSide(
                turn.Generation,
                ignoredToolCall ? SideQuestion.CannotUseTools : SideQuestion.NoAnswer);
            return;
        }

        RememberSide(turn.Generation, turn.Question, answer);
    }

    public void Fail(SideQuestionTurn turn, string message) => FailSide(turn.Generation, message);

    // Snapshots are taken under _sideGate but delivered outside it, so two
    // threads can deliver out of order. A snapshot older than the last
    // delivered one is dropped, which keeps a stale update from covering a clear.
    private void Publish(SideQuestionSnapshot? snapshot, long version)
    {
        lock (_publishGate)
        {
            if (version < _published)
            {
                return;
            }

            _published = version;
            if (snapshot is not null)
            {
                Changed?.Invoke(this, snapshot);
            }
        }
    }

    private bool Occupied() =>
        _sideRunning
        || _sideExchanges.Count > 0
        || _sidePending is not null
        || _sideFailure is not null;

    private void NoteSideThinking(long generation)
    {
        SideQuestionSnapshot snapshot;
        long version;
        lock (_sideGate)
        {
            if (generation != _sideGeneration || !_sideRunning || _sideThinking)
            {
                return;
            }

            _sideThinking = true;
            snapshot = CaptureSide(announce: false, out version);
        }

        Publish(snapshot, version);
    }

    private void NoteSideLive(long generation, string live)
    {
        SideQuestionSnapshot snapshot;
        long version;
        lock (_sideGate)
        {
            if (generation != _sideGeneration || !_sideRunning)
            {
                return;
            }

            _sideLive = live;
            snapshot = CaptureSide(announce: false, out version);
        }

        Publish(snapshot, version);
    }

    private void RememberSide(long generation, string question, string answer)
    {
        SideQuestionSnapshot snapshot;
        long version;
        lock (_sideGate)
        {
            if (generation != _sideGeneration)
            {
                return;
            }

            _sideExchanges.Add(new SideExchange(question, answer));
            while (_sideExchanges.Count > SideQuestion.MemoryLimit)
            {
                _sideExchanges.RemoveAt(0);
            }

            _sidePending = null;
            _sideLive = string.Empty;
            _sideFailure = null;
            _sideThinking = false;
            _sideRunning = false;
            snapshot = CaptureSide(announce: false, out version);
        }

        Publish(snapshot, version);
    }

    private void FailSide(long generation, string message)
    {
        SideQuestionSnapshot snapshot;
        long version;
        lock (_sideGate)
        {
            if (generation != _sideGeneration)
            {
                return;
            }

            _sideFailure = message;
            _sideThinking = false;
            _sideRunning = false;
            snapshot = CaptureSide(announce: false, out version);
        }

        Publish(snapshot, version);
    }

    // Callers hold _sideGate.
    private SideQuestionSnapshot CaptureSide(bool announce, out long version)
    {
        version = ++_version;
        return new SideQuestionSnapshot(
            announce,
            [.. _sideExchanges],
            _sideRunning,
            _sidePending ?? string.Empty,
            _sideLive,
            _sideRunning ? null : _sideFailure,
            _sideThinking);
    }

    public void Clear(bool announce)
    {
        bool publish;
        long version;
        lock (_sideGate)
        {
            var occupied = Occupied();
            version = ++_version;
            _sideSource?.Cancel();
            _sideSource?.Dispose();
            _sideSource = null;
            _sideGeneration++;
            _sideExchanges.Clear();
            _sidePending = null;
            _sideLive = string.Empty;
            _sideFailure = null;
            _sideThinking = false;
            _sideRunning = false;
            publish = announce && occupied;
        }

        // A silent clear still retires every snapshot taken before it.
        Publish(publish ? SideQuestionSnapshot.Empty : null, version);
    }
}
