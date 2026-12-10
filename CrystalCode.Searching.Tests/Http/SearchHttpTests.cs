using System.Net;
using System.Net.Sockets;

using CrystalCode.Searching.Http;

namespace CrystalCode.Searching.Tests.Http;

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
}
