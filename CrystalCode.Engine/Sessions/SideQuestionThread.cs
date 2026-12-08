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
        }

        Publish(CaptureSide(announce: true));
        return turn;
    }

    public bool TryShow()
    {
        var occupied = false;
        lock (_sideGate)
        {
            occupied = _sideRunning
                || _sideExchanges.Count > 0
                || _sidePending is not null
                || _sideFailure is not null;
        }

        if (!occupied)
        {
            return false;
        }

        Publish(CaptureSide(announce: true));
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

    private void Publish(SideQuestionSnapshot snapshot) => Changed?.Invoke(this, snapshot);

    private void NoteSideThinking(long generation)
    {
        var publish = false;
        lock (_sideGate)
        {
            if (generation == _sideGeneration && _sideRunning && !_sideThinking)
            {
                _sideThinking = true;
                publish = true;
            }
        }

        if (publish)
        {
            Publish(CaptureSide(announce: false));
        }
    }

    private void NoteSideLive(long generation, string live)
    {
        var publish = false;
        lock (_sideGate)
        {
            if (generation == _sideGeneration && _sideRunning)
            {
                _sideLive = live;
                publish = true;
            }
        }

        if (publish)
        {
            Publish(CaptureSide(announce: false));
        }
    }

    private void RememberSide(long generation, string question, string answer)
    {
        var publish = false;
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
            publish = true;
        }

        if (publish)
        {
            Publish(CaptureSide(announce: false));
        }
    }

    private void FailSide(long generation, string message)
    {
        var publish = false;
        lock (_sideGate)
        {
            if (generation != _sideGeneration)
            {
                return;
            }

            _sideFailure = message;
            _sideThinking = false;
            _sideRunning = false;
            publish = true;
        }

        if (publish)
        {
            Publish(CaptureSide(announce: false));
        }
    }

    private SideQuestionSnapshot CaptureSide(bool announce)
    {
        lock (_sideGate)
        {
            return new SideQuestionSnapshot(
                announce,
                [.. _sideExchanges],
                _sideRunning,
                _sidePending ?? string.Empty,
                _sideLive,
                _sideRunning ? null : _sideFailure,
                _sideThinking);
        }
    }

    public void Clear(bool announce)
    {
        var publish = false;
        lock (_sideGate)
        {
            var occupied = _sideRunning
                || _sideExchanges.Count > 0
                || _sidePending is not null
                || _sideFailure is not null;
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

        if (publish)
        {
            Publish(SideQuestionSnapshot.Empty);
        }
    }
}
