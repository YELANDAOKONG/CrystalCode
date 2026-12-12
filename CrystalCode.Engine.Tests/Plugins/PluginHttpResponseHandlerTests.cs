using System.Net;

using CrystalCode.Engine.Authentication;
using CrystalCode.Engine.Plugins.Disk;
using CrystalCode.Plugins.Hooks;
using CrystalCode.Plugins.Hooks.Interfaces;

using Xunit;

namespace CrystalCode.Engine.Tests.Plugins;

public sealed class PluginHttpResponseHandlerTests
{
    [Fact]
    public async Task Send_ComposesBodyTransformsWithoutBufferingAndReleasesThemAfterCancellation()
    {
        using var cancel = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var source = new IncompleteBody();
        var content = new StreamContent(source);
        content.Headers.ContentLength = 10;
        var metadata = new List<PluginHttpResponse>();
        var stages = new List<MappingBody>();
        var first = new Hook(response => response with
        {
            StatusCode = HttpStatusCode.Accepted,
            TransformBodyAsync = (input, _) => AddTransform(input, stages)
        });
        var second = new Hook(response =>
        {
            metadata.Add(response);
            return response with { TransformBodyAsync = (input, _) => AddTransform(input, stages) };
        });
        using var client = Client(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }, [first, second]);
        using (var response = await client.GetAsync("https://model.example.test/", HttpCompletionOption.ResponseHeadersRead, deadline.Token))
        {
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, Assert.Single(metadata).StatusCode);
            Assert.False(metadata[0].ContentHeaders.ContainsKey("Content-Length"));
            Assert.Null(response.Content.Headers.ContentLength);
            Assert.Empty(stages);
            Assert.Equal(0, source.Reads);

            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var data = new byte[1];
            Assert.Equal(1, await stream.ReadAsync(data, deadline.Token));
            Assert.Equal((byte)'c', data[0]);
            Assert.Equal(1, source.Reads);

            var blocked = stream.ReadAsync(data, cancel.Token).AsTask();
            Assert.False(blocked.IsCompleted);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked.WaitAsync(deadline.Token));
        }

        Assert.True(source.Disposed);
        Assert.Equal(2, stages.Count);
        Assert.All(stages, stage => Assert.True(stage.Disposed));
    }

    [Fact]
    public async Task Send_UsesTheTransformedBodyForBufferedReadsAndSkipsAnInvalidResponse()
    {
        var notes = new List<string>();
        var invalid = new Hook(response => response with
        {
            StatusCode = HttpStatusCode.NotFound,
            Headers = response.Headers.SetItem("invalid header name", ["value"])
        });
        var replace = new Hook(response =>
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return response with
            {
                ContentHeaders = response.ContentHeaders.SetItem("Content-Type", ["application/json"]),
                TransformBodyAsync = (_, _) => ValueTask.FromResult<Stream>(new MemoryStream("{\"updated\":true}"u8.ToArray()))
            };
        });
        using var client = Client(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("original") },
            [invalid, replace],
            notes.Add);

        using var response = await client.GetAsync("https://model.example.test/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("{\"updated\":true}", await response.Content.ReadAsStringAsync());
        Assert.Contains("http-response was skipped", Assert.Single(notes), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_ReportsBodyFailuresWithoutExposingPluginExceptionText()
    {
        var notes = new List<string>();
        var hook = new Hook(response => response with
        {
            TransformBodyAsync = (_, _) => throw new InvalidOperationException("private-test-value")
        });
        using var client = Client(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("original") },
            [hook], notes.Add);
        using var response = await client.GetAsync("https://model.example.test/", HttpCompletionOption.ResponseHeadersRead);

        var exception = await Assert.ThrowsAnyAsync<IOException>(() => response.Content.ReadAsStreamAsync());

        Assert.Equal("A raw hook failed to transform the HTTP response body.", exception.Message);
        Assert.Null(exception.InnerException);
        Assert.Contains("http-response-body failed: InvalidOperationException", Assert.Single(notes), StringComparison.Ordinal);
    }

    private static HttpClient Client(HttpResponseMessage response, IPluginRawHook[] hooks, Action<string>? report = null)
    {
        var pipeline = new PluginHookPipeline([], report, hooks);
        var credential = new ProviderCredential(string.Empty)
        {
            InferenceHooks = new PluginHttpHooks(() => pipeline, () =>
                new PluginHttpContext("test", "model", "test", PluginHttpPurpose.Turn, "session", null))
        };
        return credential.CreateInferenceHttpClient(TimeSpan.FromSeconds(5), new Transport(response));
    }

    private static ValueTask<Stream> AddTransform(Stream input, List<MappingBody> stages)
    {
        var stage = new MappingBody(input);
        stages.Add(stage);
        return ValueTask.FromResult<Stream>(stage);
    }

    private sealed class Hook(Func<PluginHttpResponse, PluginHttpResponse?> rewrite) : IPluginRawHook
    {
        public ValueTask<PluginHttpResponse?> RewriteHttpResponseAsync(
            PluginHttpResponse response, PluginHttpContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(rewrite(response));
    }

    private sealed class Transport(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response);
    }

    private sealed class IncompleteBody() : MemoryStream("a"u8.ToArray())
    {
        public bool Disposed { get; private set; }
        public int Reads { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reads++;
            if (Position == Length)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return await base.ReadAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class MappingBody(Stream input) : Stream
    {
        public bool Disposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await input.ReadAsync(buffer, cancellationToken);
            foreach (ref var value in buffer.Span[..count])
            {
                value++;
            }

            return count;
        }

        protected override void Dispose(bool disposing)
        {
            // Leave the input open so the host must dispose its own pipeline.
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
