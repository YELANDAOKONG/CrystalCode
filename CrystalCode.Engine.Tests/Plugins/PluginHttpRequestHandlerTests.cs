using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Crystal.Reasoning;

using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Plugins.Disk;
using CrystalCode.Plugins.Clients;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Hooks.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Plugins;

public sealed class PluginHttpRequestHandlerTests
{
    [Fact]
    public async Task Send_AppliesHooksInOrderAfterAuthenticationOnBothAttempts()
    {
        var received = new List<(string? Credential, string? RequestId, string Body)>();
        var notes = new List<string>();
        var contexts = new List<PluginHttpContext>();
        var responses = new List<(HttpStatusCode Status, PluginHttpContext Context)>();
        var endpoint = new Uri("https://proxy.example.test/generate");
        var rewrite = new Hook((request, provider, model) =>
        {
            Assert.Equal("account", provider);
            Assert.Equal("model", model);
            Assert.Equal("original", Encoding.UTF8.GetString(request.Body!.Value.AsSpan()));
            return request with
            {
                Method = HttpMethod.Put,
                Uri = endpoint,
                ContentHeaders = request.ContentHeaders.SetItem("Content-Type", ["application/json"]),
                Body = [.. "{\"changed\":true}"u8]
            };
        });
        var throwing = new Hook((_, _, _) => throw new InvalidOperationException("private-test-value"));
        var invalid = new Hook((request, _, _) => request with { Uri = new Uri("/relative", UriKind.Relative) });
        var sign = new Hook((request, _, _) =>
        {
            Assert.Equal(endpoint, request.Uri);
            var authorization = Assert.Single(request.Headers["authorization"]);
            return request with { Headers = request.Headers.SetItem("x-signature", [authorization]) };
        });
        var observer = new HttpHook(
            context => contexts.Add(context),
            (response, context) =>
            {
                responses.Add((response.StatusCode, context));
                return response with
                {
                    StatusCode = HttpStatusCode.Accepted,
                    Headers = response.Headers.SetItem("x-processed", ["yes"])
                };
            });
        var pipeline = new PluginHookPipeline([], notes.Add, [rewrite, throwing, invalid, sign, observer],
            new Dictionary<IPluginRawHook, string> { [throwing] = "throwing-plugin", [invalid] = "invalid-plugin" });
        var transport = new Transport(async (request, token) =>
        {
            Assert.Equal(endpoint, request.RequestUri);
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal(HttpVersion.Version20, request.Version);
            Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, request.VersionPolicy);
            Assert.Equal("application/json", request.Content!.Headers.ContentType?.MediaType);
            var authorization = request.Headers.Authorization?.ToString();
            Assert.Equal(authorization, Assert.Single(request.Headers.GetValues("x-signature")));
            received.Add((authorization, Assert.Single(request.Headers.GetValues("x-request-id")),
                await request.Content.ReadAsStringAsync(token)));
            return new HttpResponseMessage(received.Count == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.OK);
        });
        var credential = new ProviderCredential(string.Empty, new RetryingAuthentication { InnerHandler = transport })
        {
            InferenceHooks = new PluginHttpHooks(() => pipeline, () =>
                new PluginHttpContext("account", "model", "responses", PluginHttpPurpose.Compaction, "child", "parent"))
        };
        using var client = credential.CreateInferenceHttpClient(TimeSpan.FromSeconds(5));
        using var original = new HttpRequestMessage(HttpMethod.Post, "https://model.example.test/inference")
        {
            Content = new StringContent("original"),
            Version = HttpVersion.Version20
        };
        original.Headers.Add("x-request-id", "request-1");
        original.Options.Set(ProviderHttpRequestOptions.AdditionalAttempt,
            retry => retry.Headers.Add("x-request-id", "request-2"));
        var reasoning = new ReasoningOptions(tokenBudget: 300);
        original.Options.Set(ProviderHttpRequestOptions.Reasoning, reasoning);
        original.Options.Set(ProviderHttpRequestOptions.IsStreaming, true);

        using var response = await client.SendAsync(original);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("yes", Assert.Single(response.Headers.GetValues("x-processed")));
        var observed = Assert.Single(responses);
        Assert.Equal(HttpStatusCode.OK, observed.Status);
        Assert.Equal(PluginHttpPurpose.Compaction, observed.Context.Purpose);
        Assert.NotEqual(Guid.Empty, observed.Context.InferenceId);
        Assert.Equal("parent", observed.Context.ParentSessionId);
        Assert.Same(reasoning, observed.Context.Reasoning);
        Assert.True(observed.Context.IsStreaming);
        Assert.Equal(2, contexts.Count);
        Assert.All(contexts, context => Assert.Same(observed.Context, context));
        Assert.Equal(
            [("Bearer sample-1", "request-1", "{\"changed\":true}"), ("Bearer sample-2", "request-2", "{\"changed\":true}")],
            received);
        Assert.Equal(HttpMethod.Post, original.Method);
        Assert.Equal(2, notes.Count);
        Assert.Contains("Raw hook 'throwing-plugin' http-request was skipped: InvalidOperationException", notes);
        Assert.Contains("Raw hook 'invalid-plugin' http-request was skipped: InvalidOperationException", notes);
    }

    [Fact]
    public async Task Send_StopsWhenTheHookCancels()
    {
        using var cancellation = new CancellationTokenSource();
        var hook = new Hook((_, _, _) =>
        {
            cancellation.Cancel();
            return null;
        });
        var pipeline = new PluginHookPipeline([], rawHooks: [hook]);
        var transport = new Transport((_, _) => throw new InvalidOperationException("Unexpected send."));
        var credential = new ProviderCredential(string.Empty)
        {
            InferenceHooks = new PluginHttpHooks(() => pipeline, () =>
                new PluginHttpContext("api", "model", "responses", PluginHttpPurpose.Turn, "session", null))
        };
        using var client = credential.CreateInferenceHttpClient(TimeSpan.FromSeconds(5), transport);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetAsync("https://model.example.test/inference", cancellation.Token));
    }

    private sealed class HttpHook(
        Action<PluginHttpContext> request,
        Func<PluginHttpResponse, PluginHttpContext, PluginHttpResponse?> response) : IPluginRawHook
    {
        public ValueTask<PluginHttpRequest?> RewriteHttpRequestAsync(
            PluginHttpRequest value, PluginHttpContext context, CancellationToken cancellationToken)
        {
            request(context);
            return ValueTask.FromResult<PluginHttpRequest?>(null);
        }

        public ValueTask<PluginHttpResponse?> RewriteHttpResponseAsync(
            PluginHttpResponse value, PluginHttpContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(response(value, context));
    }

    private sealed class Hook(Func<PluginHttpRequest, string, string, PluginHttpRequest?> rewrite) : IPluginRawHook
    {
        public ValueTask<PluginHttpRequest?> RewriteHttpRequestAsync(
            PluginHttpRequest request, string provider, string model, CancellationToken cancellationToken) =>
            ValueTask.FromResult(rewrite(request, provider, model));
    }

    private sealed class Transport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }

    private sealed class RetryingAuthentication : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sample-1");
            var first = await base.SendAsync(request, cancellationToken);
            if (first.StatusCode != HttpStatusCode.Unauthorized)
            {
                return first;
            }

            first.Dispose();
            using var retry = new HttpRequestMessage(request.Method, request.RequestUri)
            {
                Version = request.Version,
                VersionPolicy = request.VersionPolicy,
                Content = new ByteArrayContent(await request.Content!.ReadAsByteArrayAsync(cancellationToken))
            };
            retry.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "sample-2");
            request.Options.TryGetValue(ProviderHttpRequestOptions.AdditionalAttempt, out var prepareRetry);
            prepareRetry!(retry);
            return await base.SendAsync(retry, cancellationToken);
        }
    }
}
