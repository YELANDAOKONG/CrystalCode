namespace CrystalCode.Engine.Sessions;

/// <summary>
/// Follow-up prompts typed while a turn is running. Ctrl+C reaches it from
/// another thread, so every member takes the lock.
/// </summary>
public sealed class MessageQueue
{
    private readonly object _gate = new();
    private readonly List<(SessionContent Content, bool Interrupts, string? Origin)> _items = [];
    private TaskCompletionSource? _inputAvailable;

    internal Task WhenNotEmpty()
    {
        lock (_gate)
        {
            return _items.Count > 0
                ? Task.CompletedTask
                : (_inputAvailable ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    public bool InterruptAfterTools
    {
        get
        {
            lock (_gate)
            {
                return _items.Any(static item => item.Interrupts);
            }
        }
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (_gate)
        {
            return [.. _items.Select(static item => item.Content.ToLegacyText())];
        }
    }

    internal IReadOnlyList<SessionContent> Contents()
    {
        lock (_gate)
        {
            return [.. _items.Select(static item => item.Content)];
        }
    }

    public void Enqueue(string text, bool interruptAfterTools = true, bool preserveText = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        Enqueue(preserveText ? SessionContent.Literal(text) : SessionContent.Legacy(text.Trim()), null, interruptAfterTools);
    }

    internal void Enqueue(SessionContent content, string? origin, bool interruptAfterTools)
    {
        if (content.IsEmpty)
        {
            return;
        }

        lock (_gate)
        {
            _items.Add((content, interruptAfterTools, origin));
            _inputAvailable?.SetResult();
            _inputAvailable = null;
        }
    }

    public string? Drain() => DrainContent()?.ToLegacyText();

    internal SessionContent? DrainContent()
    {
        lock (_gate)
        {
            if (_items.Count == 0)
            {
                return null;
            }

            var parts = new List<SessionContentPart>();
            foreach (var item in _items)
            {
                if (parts.Count > 0)
                {
                    parts.Add(new SessionTextPart("\n\n"));
                }

                parts.AddRange(item.Content.Parts);
            }

            _items.Clear();
            return new SessionContent(parts);
        }
    }

    /// <summary>
    /// Removes the most recently queued message and returns it, or null when
    /// the queue is empty.
    /// </summary>
    public string? RemoveLast() => RetractLast()?.Content.ToLegacyText();

    internal (SessionContent Content, string? Origin)? RetractLast()
    {
        lock (_gate)
        {
            if (_items.Count == 0)
            {
                return null;
            }

            var item = _items[^1];
            _items.RemoveAt(_items.Count - 1);
            return (item.Content, item.Origin);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
        }
    }
}
