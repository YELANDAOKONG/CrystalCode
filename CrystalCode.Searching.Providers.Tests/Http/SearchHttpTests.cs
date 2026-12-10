using System.Net;
using System.Net.Sockets;

using CrystalCode.Searching;
using CrystalCode.Searching.Providers.Http;

namespace CrystalCode.Searching.Providers.Tests.Http;

public sealed class SearchHttpTests
{
    [Fact]
    public async Task Shared_DoesNotFollowARedirectOnItsOwn()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer);
            var reply = "HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:1/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(reply));
        });

        using var response = await SearchHttp.SharedClient.GetAsync($"http://127.0.0.1:{port}/");
        await server;

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.BadRequest, false)]
    public async Task ReportsAnHttpStatusFailure(HttpStatusCode status, bool canFallBack)
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => TestResponses.Status(status));

        var exception = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler));

        Assert.Equal($"Parallel search failed with HTTP status {(int)status}.", exception.Message);
        Assert.Equal(canFallBack, exception.CanFallBack);
    }

    [Fact]
    public async Task ReportsANetworkFailure()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            _ => throw new HttpRequestException("boom"));

        var exception = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler));

        Assert.Equal("Network request failed or timed out.", exception.Message);
        Assert.True(exception.CanFallBack);
    }

    [Fact]
    public async Task CapsTheResponseSize()
    {
        var handler = new FakeHttpMessageHandler().Respond(
            new string('a', SearchHttp.MaximumResponseBytes + 1));

        var exception = await Assert.ThrowsAsync<SearchException>(
            () => TestSearch.RunAsync(handler));

        Assert.Contains("Response too large", exception.Message, StringComparison.Ordinal);
    }
}
