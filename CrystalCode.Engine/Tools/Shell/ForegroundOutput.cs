using System.Text;

namespace CrystalCode.Engine.Tools.Shell;

internal sealed class ForegroundOutput(string id, Action<ForegroundOutput> remove) : IDisposable
{
    private readonly StringBuilder _tail = new();

    internal void Append(ReadOnlySpan<char> chunk)
    {
        lock (_tail)
        {
            _tail.Append(chunk);
            if (_tail.Length > BashPreview.Capacity)
            {
                _tail.Remove(0, _tail.Length - BashPreview.Capacity);
            }
        }
    }

    internal BashPreview Snapshot()
    {
        lock (_tail)
        {
            return new(id, false, _tail.ToString());
        }
    }

    public void Dispose() => remove(this);
}
