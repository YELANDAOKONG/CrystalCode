using Crystal.Chat;

using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Sessions;

internal sealed class SessionRecall
{
    private readonly object _gate = new();
    private CancellationTokenSource? _source;
    private bool _pending;
    private bool _spoiled;
    private SessionContent? _content;
    private ChatMessage? _message;
    private string? _origin;
    private string? _draftOrigin;
    private int _baseline;

    public bool Pending
    {
        get
        {
            lock (_gate)
            {
                return _pending;
            }
        }
    }

    public bool TryCancel(MessageQueue queue, SessionResources resources, string? draftOrigin)
    {
        CancellationTokenSource source;
        lock (_gate)
        {
            if (_source is null || _content is null || queue.Count > 0 || !resources.Holds(_content))
            {
                return false;
            }

            source = _source;
            _source = null;
            _pending = true;
            _draftOrigin = draftOrigin ?? _origin;
        }

        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // FinishTurn already took the source. Leave a pending recall for
            // it to collect. Returning false here would clear the composer
            // or count as an exit press.
        }

        return true;
    }

    public void Open(ChatMessage message, SessionContent content, string? origin, int baseline, CancellationTokenSource source)
    {
        lock (_gate)
        {
            _content = content;
            _message = message;
            _origin = origin;
            _baseline = baseline;
            _source = source;
            _pending = false;
            _spoiled = false;
        }
    }


    public void EndTurn()
    {
        lock (_gate)
        {
            _source = null;
        }
    }

    /// <summary>
    /// Closes the recall window. A recall already accepted is dropped when
    /// output arrives before the turn is collected.
    /// </summary>
    public void Close()
    {
        lock (_gate)
        {
            _source = null;
            if (_pending)
            {
                _spoiled = true;
            }
        }
    }

    public UserMessageRecalled? Collect(List<ChatItem> transcript, SessionArchive archive, SessionResources resources)
    {
        ChatMessage? message;
        SessionContent? content;
        lock (_gate)
        {
            message = _pending && !_spoiled ? _message : null;
            content = _content;
            _pending = false;
            _source = null;
            _spoiled = false;
            _content = null;
            _message = null;
        }

        if (message is null || content is null || transcript.Count != _baseline
            || transcript.Count == 0 || !ReferenceEquals(transcript[^1], message)
            || !resources.Holds(content) || !archive.TryRemoveLast(message))
        {
            return null;
        }

        transcript.RemoveAt(transcript.Count - 1);
        resources.RestoreDraft(content, _draftOrigin);
        return new UserMessageRecalled(content.ToLegacyText()) { Origin = _origin, Content = content };
    }
}
