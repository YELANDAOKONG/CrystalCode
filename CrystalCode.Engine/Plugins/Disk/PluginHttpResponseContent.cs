using System.Net;

namespace CrystalCode.Engine.Plugins.Disk;

internal sealed class PluginHttpResponseContent(
    HttpContent source,
    Func<Stream, CancellationToken, ValueTask<Stream>> transform,
    Action<Exception> report) : HttpContent
{
    protected override async Task SerializeToStreamAsync(
        Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        await using var body = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await body.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) =>
        OpenAsync(cancellationToken);

    protected override Task<Stream> CreateContentReadStreamAsync() =>
        OpenAsync(CancellationToken.None);

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        try
        {
            base.Dispose(disposing);
        }
        finally
        {
            if (disposing)
            {
                source.Dispose();
            }
        }
    }

    private async Task<Stream> OpenAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sourceStream = await source.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        // A decorator may close its input. The source content remains its sole owner.
        var borrowed = new PluginHttpResponseStream(sourceStream);
        PluginHttpResponseStream? body = null;
        try
        {
            var result = await transform(borrowed, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The raw hook returned no response body stream.");
            body = ReferenceEquals(result, borrowed) ? borrowed : new PluginHttpResponseStream(result, report);
            if (!body.CanRead)
            {
                throw new InvalidOperationException("The raw hook returned an unreadable response body stream.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            return body;
        }
        catch (Exception exception)
        {
            if (body is not null)
            {
                await body.DisposeAsync().ConfigureAwait(false);
            }

            if (exception is OperationCanceledException or PluginHttpResponseBodyException)
            {
                throw;
            }

            throw PluginHttpResponseStream.Failure(report, exception);
        }
    }
}
