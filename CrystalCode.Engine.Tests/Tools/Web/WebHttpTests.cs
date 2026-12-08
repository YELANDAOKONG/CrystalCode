using System.Net;
using System.Net.Sockets;

using CrystalCode.Engine.Tools.Web;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Web;

/// <summary>
/// Exercises the real connection path of the <c>webfetch</c> client against a
/// listener on this machine; nothing leaves the loopback interface.
/// </summary>
public sealed class WebHttpTests
{
    [Fact]
    public async Task Public_RefusesToConnectToALoopbackServer()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = listener.AcceptTcpClientAsync();

        using var http = WebHttp.CreatePublic(proxy: null);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => http.GetAsync($"http://127.0.0.1:{port}/"));

        Assert.IsType<WebAddressRefusedException>(exception.InnerException);
        Assert.False(accepted.IsCompleted);
    }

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

        using var response = await WebHttp.Shared.GetAsync($"http://127.0.0.1:{port}/");
        await server;

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
    }

    [Fact]
    public async Task Fetch_ThroughThePublicClient_ReportsTheRefusalToTheModel()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var tool = new WebFetchTool(WebHttp.CreatePublic(proxy: null), proxy: null);

        var output = await tool.InvokeAsync(
            new Crystal.Tools.ToolCall("1", WebFetchTool.ToolName, $$"""{"url":"http://127.0.0.1:{{port}}/"}""", Crystal.Tools.ToolInputKind.Json));

        Assert.Equal(Crystal.Tools.ToolResultStatus.Failure, output.Status);
        Assert.Equal(WebAddressPolicy.RefusalText, output.Text);
    }

    [Fact]
    public async Task Public_ReachesAPageThroughAConfiguredProxy()
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var proxyPort = ((IPEndPoint)proxy.LocalEndpoint).Port;
        string? requestLine = null;
        var server = Task.Run(async () =>
        {
            using var client = await proxy.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[4096];
            var read = await stream.ReadAsync(buffer);
            requestLine = System.Text.Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0];
            var reply = "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(reply));
        });
        using var http = WebHttp.CreatePublic(new WebProxy($"http://127.0.0.1:{proxyPort}"));

        var text = await http.GetStringAsync("http://pages.example/doc");
        await server;

        Assert.Equal("ok", text);
        Assert.Equal("GET http://pages.example/doc HTTP/1.1", requestLine);
    }

    [Fact]
    public async Task Fetch_ThroughAProxy_ReachesAHostOnlyTheProxyCanResolve()
    {
        using var proxyListener = new TcpListener(IPAddress.Loopback, 0);
        proxyListener.Start();
        var proxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await proxyListener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[4096];
            _ = await stream.ReadAsync(buffer);
            var reply = "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(reply));
        });
        var proxy = new WebProxy($"http://127.0.0.1:{proxyPort}");
        var tool = new WebFetchTool(WebHttp.CreatePublic(proxy), proxy);

        // The name does not resolve on this machine, as under a proxy that owns DNS.
        var output = await tool.InvokeAsync(
            new Crystal.Tools.ToolCall("1", WebFetchTool.ToolName, """{"url":"http://only-the-proxy-knows.invalid/"}""", Crystal.Tools.ToolInputKind.Json));
        await server;

        Assert.Equal(Crystal.Tools.ToolResultStatus.Success, output.Status);
        Assert.Equal("hello", output.Text);
    }

    [Fact]
    public async Task Fetch_ThroughAProxy_StillRefusesAPrivateLiteral()
    {
        var proxy = new WebProxy("http://127.0.0.1:9");
        var tool = new WebFetchTool(WebHttp.CreatePublic(proxy), proxy);

        var output = await tool.InvokeAsync(
            new Crystal.Tools.ToolCall("1", WebFetchTool.ToolName, """{"url":"http://169.254.169.254/latest/meta-data/"}""", Crystal.Tools.ToolInputKind.Json));

        Assert.Equal(Crystal.Tools.ToolResultStatus.Failure, output.Status);
        Assert.Equal(WebAddressPolicy.RefusalText, output.Text);
    }
}
