using System.Net;
using System.Net.Sockets;

namespace CrystalCode.Engine.Tools.Web;

/// <summary>
/// Provides the shared HTTP client for webfetch. The tool times each request.
/// </summary>
public static class WebHttp
{
    private static readonly Lazy<HttpClient> PublicClient = new(() => Create(proxy: null, useProxy: true));

    /// <summary>
    /// Gets the client for <c>webfetch</c>. It connects only to public
    /// addresses and never follows a redirect itself; the fetcher follows each
    /// hop and checks it.
    /// </summary>
    public static HttpClient Public => PublicClient.Value;

    /// <summary>Gets the proxy <see cref="Public"/> uses: the system proxy and the proxy environment variables.</summary>
    public static IWebProxy PublicProxy => HttpClient.DefaultProxy;

    /// <summary>Creates the <c>webfetch</c> client with an explicit proxy. A test passes null for a direct client.</summary>
    internal static HttpClient CreatePublic(IWebProxy? proxy) => Create(proxy, useProxy: proxy is not null);

    private static HttpClient Create(IWebProxy? proxy, bool useProxy)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            AllowAutoRedirect = false,
            UseProxy = useProxy,
            ConnectCallback = ConnectPublicAsync
        };
        if (proxy is not null)
        {
            handler.Proxy = proxy;
        }

        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    // A direct connection resolves the name here and connects to an address
    // that passed the check, so a name cannot pass and then connect elsewhere.
    // When the connection is to a proxy, the endpoint is the operator's proxy,
    // not the page's server, and it is often on this machine; it is trusted
    // as configured. The proxy then resolves the page's host, which this
    // client cannot see: the pre-request host check on the URL and on every
    // redirect still applies, but a name that only the proxy resolves to a
    // private address is not caught.
    private static async ValueTask<Stream> ConnectPublicAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        var target = context.InitialRequestMessage?.RequestUri;
        var viaProxy = target is null
            || !string.Equals(target.DnsSafeHost, host, StringComparison.OrdinalIgnoreCase)
            || target.Port != context.DnsEndPoint.Port;
        if (viaProxy)
        {
            var proxySocket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await proxySocket.ConnectAsync(context.DnsEndPoint, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(proxySocket, ownsSocket: true);
            }
            catch
            {
                proxySocket.Dispose();
                throw;
            }
        }

        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        var allowed = addresses.Where(WebAddressPolicy.IsPublic).ToArray();
        if (allowed.Length == 0)
        {
            throw new WebAddressRefusedException();
        }

        Exception? last = null;
        foreach (var address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), cancellationToken)
                    .ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception exception) when (exception is SocketException)
            {
                socket.Dispose();
                last = exception;
            }
        }

        throw new HttpRequestException("Connection failed.", last);
    }
}
