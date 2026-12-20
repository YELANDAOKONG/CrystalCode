using System.Threading.Channels;

using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Tools.Shell;

/// <summary>Queue one read per dirty source. Pipe readers never wait for an observer.</summary>
internal sealed class BashEventPump
{
    private readonly HashSet<Func<SessionEvent?>> _pending = [];
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(1);
    private readonly Task _worker;

    internal BashEventPump(Action<SessionEvent> publish) => _worker = RunAsync(publish);

    internal Action Register(Func<SessionEvent?> read) => () => Signal(read);

    private void Signal(Func<SessionEvent?> read)
    {
        lock (_pending)
        {
            if (_pending.Add(read) && _pending.Count == 1)
            {
                _wake.Writer.TryWrite(true);
            }
        }
    }

    internal Task CompleteAsync()
    {
        _wake.Writer.TryComplete();
        return _worker;
    }

    private async Task RunAsync(Action<SessionEvent> publish)
    {
        await foreach (var _ in _wake.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            await Task.Delay(80).ConfigureAwait(false);
            Func<SessionEvent?>[] batch;
            lock (_pending)
            {
                batch = [.. _pending];
                _pending.Clear();
            }

            // Taking a snapshot acquires the source lock. Never hold the queue lock here.
            foreach (var read in batch)
            {
                if (read() is { } change)
                {
                    publish(change);
                }
            }
        }
    }
}
