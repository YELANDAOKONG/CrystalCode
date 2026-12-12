using CrystalCode.Plugins.Hooks;

namespace CrystalCode.Engine.Plugins.Disk;

internal sealed class PluginHttpResponseHandler(HttpMessageHandler inner, PluginHttpHooks hooks) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var call = hooks.Begin(request);
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (call is not { } active)
        {
            return response;
        }

        try
        {
            var current = new PluginHttpResponse(
                response.StatusCode,
                PluginHttpHeaders.Snapshot(response.Headers),
                PluginHttpHeaders.Snapshot(response.Content.Headers));
            foreach (var hook in active.Pipeline.RawHooks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var next = await hook.RewriteHttpResponseAsync(current, active.Context, cancellationToken)
                        .ConfigureAwait(false);
                    if (next is not null)
                    {
                        current = Apply(response, current, next, exception =>
                            active.Pipeline.ReportHttpHookFailure(hook, "http-response-body", exception, skipped: false));
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    active.Pipeline.ReportHttpHookFailure(hook, "http-response", exception);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static PluginHttpResponse Apply(
        HttpResponseMessage response,
        PluginHttpResponse current,
        PluginHttpResponse next,
        Action<Exception> reportBodyFailure)
    {
        var contentHeaders = next.ContentHeaders;
        if (next.TransformBodyAsync is not null
            && current.ContentHeaders.TryGetValue("Content-Length", out var previousLength)
            && contentHeaders.TryGetValue("Content-Length", out var nextLength)
            && previousLength.AsSpan().SequenceEqual(nextLength.AsSpan()))
        {
            // An inherited length describes the previous body.
            contentHeaders = contentHeaders.Remove("Content-Length");
        }

        using var candidate = new HttpResponseMessage(next.StatusCode) { Content = new ByteArrayContent([]) };
        PluginHttpHeaders.Copy(candidate.Headers, next.Headers);
        PluginHttpHeaders.Copy(candidate.Content.Headers, contentHeaders);

        var content = response.Content;
        if (next.TransformBodyAsync is { } transform)
        {
            content = new PluginHttpResponseContent(content, transform, reportBodyFailure);
            response.Content = content;
        }

        if (response.StatusCode != next.StatusCode)
        {
            response.StatusCode = next.StatusCode;
            response.ReasonPhrase = null;
        }

        response.Headers.Clear();
        PluginHttpHeaders.Copy(response.Headers, next.Headers);
        content.Headers.Clear();
        PluginHttpHeaders.Copy(content.Headers, contentHeaders);
        return next with { ContentHeaders = contentHeaders, TransformBodyAsync = null };
    }
}
