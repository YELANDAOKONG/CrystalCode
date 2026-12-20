using System.Text;

using CrystalCode.Engine.Events;

namespace CrystalCode.Engine.Tools.Shell;

internal sealed class ForegroundOutput : IDisposable
{
    private readonly StringBuilder _tail = new();
    private readonly string _id;
    private readonly Action<ForegroundOutput> _remove;
    private readonly Action? _signal;
    private bool _finished;
    private bool _dirty;

    internal ForegroundOutput(string id, Action<ForegroundOutput> remove, BashEventPump? pump)
    {
        _id = id;
        _remove = remove;
        _signal = pump?.Register(ReadChange);
    }

    internal void Signal()
    {
        if (!_dirty)
        {
            _dirty = true;
            _signal?.Invoke();
        }
    }

    private BashPreviewChanged ReadChange()
    {
        lock (_tail)
        {
            _dirty = false;
            return new(_id, _finished ? "" : _tail.ToString(), _finished);
        }
    }

    internal void Append(ReadOnlySpan<char> chunk)
    {
        lock (_tail)
        {
            _tail.Append(chunk);
            if (_tail.Length > BashPreview.Capacity)
            {
                _tail.Remove(0, _tail.Length - BashPreview.Capacity);
            }
            Signal();
        }
    }

    internal BashPreview Snapshot()
    {
        lock (_tail)
        {
            return new(_id, false, _tail.ToString());
        }
    }

    public void Dispose()
    {
        _remove(this);
        lock (_tail)
        {
            _finished = true;
            Signal();
        }
    }
}
