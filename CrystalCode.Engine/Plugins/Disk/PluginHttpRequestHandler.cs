using System.Collections.Immutable;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;

using CrystalCode.Plugins.Hooks;

namespace CrystalCode.Engine.Plugins.Disk;

internal sealed class PluginHttpRequestHandler(
    HttpMessageHandler transport,
    Func<PluginHookPipeline> currentPipeline,
    string provider,
    string model) : DelegatingHandler(transport)
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var pipeline = currentPipeline();
        if (pipeline.RawHooks.Count == 0)
        {
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        using var replacement = await RewriteAsync(request, pipeline, cancellationToken).ConfigureAwait(false);
        return await base.SendAsync(replacement ?? request, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<HttpRequestMessage?> RewriteAsync(
        HttpRequestMessage request,
        PluginHookPipeline pipeline,
        CancellationToken cancellationToken)
    {
        var content = request.Content;
        var current = new PluginHttpRequest(
            request.Method,
            request.RequestUri!,
            SnapshotHeaders(request.Headers),
            SnapshotHeaders(content?.Headers),
            content is null
                ? null
                : ImmutableCollectionsMarshal.AsImmutableArray(
                    await content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false)));

        HttpRequestMessage? accepted = null;
        try
        {
            foreach (var hook in pipeline.RawHooks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var next = await hook.RewriteHttpRequestAsync(current, provider, model, cancellationToken)
                        .ConfigureAwait(false);
                    if (next is null)
                    {
                        continue;
                    }

                    var replacement = CreateReplacement(request, next);
                    accepted?.Dispose();
                    accepted = replacement;
                    current = next;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    pipeline.ReportHttpHookFailure(hook, exception);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return accepted;
        }
        catch
        {
            accepted?.Dispose();
            throw;
        }
    }

    private static HttpRequestMessage CreateReplacement(HttpRequestMessage original, PluginHttpRequest next)
    {
        if (next.Method is null || next.Uri is not { IsAbsoluteUri: true, Scheme: "http" or "https" }
            || (next.Body is null && next.ContentHeaders.Count != 0))
        {
            throw new InvalidOperationException("The raw hook returned an invalid HTTP request.");
        }

        var request = new HttpRequestMessage(next.Method, next.Uri)
        {
            Version = original.Version,
            VersionPolicy = original.VersionPolicy
        };
        try
        {
            foreach (var option in original.Options)
            {
                request.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
            }

            CopyHeaders(request.Headers, next.Headers);
            if (next.Body is { } body)
            {
                request.Content = new ReadOnlyMemoryContent(body.AsMemory());
                CopyHeaders(request.Content.Headers, next.ContentHeaders);
            }

            return request;
        }
        catch
        {
            request.Dispose();
            throw;
        }
    }

    private static ImmutableDictionary<string, ImmutableArray<string>> SnapshotHeaders(HttpHeaders? headers) =>
        headers is null
            ? ImmutableDictionary.Create<string, ImmutableArray<string>>(StringComparer.OrdinalIgnoreCase)
            : headers.NonValidated.ToImmutableDictionary(
                header => header.Key, header => header.Value.ToImmutableArray(), StringComparer.OrdinalIgnoreCase);

    private static void CopyHeaders(
        HttpHeaders destination,
        ImmutableDictionary<string, ImmutableArray<string>> headers)
    {
        foreach (var header in headers)
        {
            if (header.Value.Any(value => value is null || value.Any(character =>
                    (character < ' ' && character != '\t') || character == '\u007f'))
                || !destination.TryAddWithoutValidation(header.Key, header.Value))
            {
                throw new InvalidOperationException("The raw hook returned an invalid HTTP header.");
            }
        }
    }
}
