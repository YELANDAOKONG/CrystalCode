using Crystal;
using Crystal.Chat;

namespace CrystalCode.Engine.Sessions;

internal sealed class TopicNaming
{
    public event EventHandler? ActivityChanged;
    public event EventHandler<TopicNamingResult>? Completed;

    public bool Running
    {
        get
        {
            lock (_gate)
            {
                return _source is not null;
            }
        }
    }

    private readonly object _gate = new();
    private string? _topic;
    private bool _byOperator;
    private bool _attempted;
    private CancellationTokenSource? _source;
    private Task? _task;
    private long _generation;

    public Task Completion
    {
        get
        {
            lock (_gate)
            {
                return _task ?? Task.CompletedTask;
            }
        }
    }

    public (string? Text, string? Source) Snapshot()
    {
        lock (_gate)
        {
            return (_topic, _topic is null ? null : _byOperator ? "operator" : "model");
        }
    }

    public void Cancel()
    {
        bool running;
        lock (_gate)
        {
            running = _source is not null;
            _generation++;
            _source?.Cancel();
            _source?.Dispose();
            _source = null;
        }

        if (running)
        {
            ActivityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Reset(string? topic, bool byOperator, bool attempted = false)
    {
        Cancel();
        lock (_gate)
        {
            _topic = topic;
            _byOperator = topic is not null && byOperator;
            _attempted = attempted;
        }
    }

    /// <summary>
    /// Starts after the first completed turn that finds the session unnamed.
    /// A failed request stays attempted, while an unclear reply allows the next attempt.
    /// </summary>
    public bool TryBeginAutomatic(bool enabled)
    {
        lock (_gate)
        {
            if (!enabled || _topic is not null || _attempted || _source is not null)
            {
                return false;
            }

            _attempted = true;
            return true;
        }
    }

    /// <summary>
    /// Starts naming. <paramref name="open"/> runs on the naming task, so a slow
    /// or failing client setup neither blocks the caller nor fails its input.
    /// </summary>
    public void Start(
        Func<(IStreamingChatClient Client, IDisposable? Lifetime)> open,
        ChatRequest request,
        bool announce)
    {
        lock (_gate)
        {
            _source?.Cancel();
            _source?.Dispose();
            _source = new CancellationTokenSource();
            var cancellationToken = _source.Token;
            var generation = ++_generation;
            if (announce)
            {
                _byOperator = false;
            }

            ActivityChanged?.Invoke(this, EventArgs.Empty);
            _task = Task.Run(() => RunAsync(open, request, generation, announce, cancellationToken));
        }
    }

    private async Task RunAsync(
        Func<(IStreamingChatClient Client, IDisposable? Lifetime)> open,
        ChatRequest request,
        long generation,
        bool announce,
        CancellationToken cancellationToken)
    {
        ChatResponse response;
        IDisposable? lifetime = null;
        try
        {
            var opened = open();
            lifetime = opened.Lifetime;
            var client = opened.Client;
            // Naming keeps a separate client and the model's own output cap.
            // The next turn may start while it runs, and reasoning counts against that cap.
            var assembler = new ChatStreamAssembler();
            await foreach (var streamEvent in client.StreamAsync(request, cancellationToken))
            {
                assembler.Apply(streamEvent);
            }

            response = assembler.ToResponse();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The cancelling path already cleared the progress row and running request.
            return;
        }
        catch (Exception exception)
        {
            // A provider timeout also arrives as a cancellation, but not ours.
            Finish(generation, null, "Topic naming failed: " + ModelRequestFailure.Describe(exception));
            return;
        }
        finally
        {
            lifetime?.Dispose();
        }

        // Outside the request's try: a save that fails here is not a naming failure.
        var read = SideQuestion.TryReadAnswer(response, out var answer, out var ignoredToolCall);
        var topic = SessionTopic.Normalize(answer);
        // The prompt answers this when the intent is unclear; the session stays unnamed.
        if (string.Equals(topic, SessionTopic.Unclear, StringComparison.OrdinalIgnoreCase))
        {
            Finish(
                generation,
                null,
                announce ? "The topic model could not tell what the session is about." : null,
                retryLater: true);
            return;
        }

        Finish(generation, topic, topic is null ? Failure(response, read, ignoredToolCall) : null);
    }

    /// <summary>
    /// Says why a reply had no usable text: a cut reply, a tool call, or an empty reply.
    /// </summary>
    private static string Failure(ChatResponse response, bool read, bool ignoredToolCall)
    {
        if (ignoredToolCall)
        {
            return "Topic naming failed: the topic model asked for a tool instead of naming the session.";
        }

        var cut = response.Candidates.Count > 0
            && response.Candidates[0].FinishReason == FinishReason.Length;
        if (cut && !read)
        {
            return "Topic naming failed: the reply was cut at the model's output limit before any text. "
                + "Lower /topic thinking or choose another /topic model.";
        }

        return "Topic naming failed: the topic model returned no text.";
    }

    private void Finish(long generation, string? topic, string? message, bool retryLater = false)
    {
        lock (_gate)
        {
            if (generation != _generation)
            {
                return;
            }

            _source?.Dispose();
            _source = null;
            if (topic is not null)
            {
                _topic = topic;
                _byOperator = false;
            }

            // An unclear greeting allows the next completed turn to try again.
            if (retryLater)
            {
                _attempted = false;
            }
        }

        // Idle goes out last so a client reading on Idle sees the saved topic and note.
        try
        {
            Completed?.Invoke(this, new TopicNamingResult(topic, message));
        }
        finally
        {
            ActivityChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
