namespace CrystalCode.Engine.Plugins.Disk;

/// <summary>Adapts a borrowed source or owns a transformed response stream.</summary>
internal sealed class PluginHttpResponseStream(Stream inner, Action<Exception>? report = null) : Stream
{
    private int _disposed;

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position
    {
        get => inner.Position;
        set => inner.Position = value;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        try
        {
            return inner.Read(buffer);
        }
        catch (Exception exception) when (report is not null
            && exception is not (OperationCanceledException or PluginHttpResponseBodyException))
        {
            throw Failure(report, exception);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        try
        {
            return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (report is not null
            && exception is not (OperationCanceledException or PluginHttpResponseBodyException))
        {
            throw Failure(report, exception);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && report is not null && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                inner.Dispose();
            }
            catch (Exception exception)
            {
                report(exception);
            }
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (report is not null && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                await inner.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                report(exception);
            }
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    internal static IOException Failure(Action<Exception> report, Exception exception)
    {
        report(exception);
        return new PluginHttpResponseBodyException();
    }
}
