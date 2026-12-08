using System.Net;
using System.Net.Sockets;

namespace CrystalCode.Engine.Tools.Web;

/// <summary>
/// Decides which network addresses <c>webfetch</c> may reach. It refuses
/// loopback, link-local (which includes cloud metadata at 169.254.169.254),
/// private, unique-local, carrier-grade NAT, multicast, and unspecified
/// addresses. Two ranges that fake-IP DNS (Clash, sing-box, V2Ray, Surge, and
/// similar) hands out to route a name through a proxy or TUN are allowed:
/// 198.18.0.0/15 and sing-box's default IPv6 range fdfe:dcba:9876::/48, so a page the model fetches cannot be used to probe the
/// operator's machine or network. The check runs on the address a connection
/// really uses, after name resolution, so a host name that resolves to a
/// private address is refused too.
/// </summary>
public static class WebAddressPolicy
{
    public const string RefusalText =
        "The address is not a public address, so the fetch was refused. webfetch reaches public web servers only.";

    /// <summary>
    /// Returns whether <paramref name="host"/> may be requested. A literal
    /// address is judged as written. A name is resolved here and must resolve
    /// only to public addresses; a name that does not resolve is let through so
    /// the request reports the ordinary network failure. When the request goes
    /// through a proxy, the proxy resolves the name, so a local lookup says
    /// nothing about where the request lands (and under fake-IP DNS it returns
    /// a made-up address); only a literal address is judged.
    /// </summary>
    public static Task<bool> IsPublicHostAsync(string host, bool viaProxy, CancellationToken cancellationToken) =>
        IsPublicHostAsync(host, viaProxy, Dns.GetHostAddressesAsync, cancellationToken);

    /// <summary>The same check with the name lookup supplied, so a test needs no network.</summary>
    internal static async Task<bool> IsPublicHostAsync(
        string host,
        bool viaProxy,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentNullException.ThrowIfNull(resolve);
        var trimmed = host.Trim('[', ']');
        if (IPAddress.TryParse(trimmed, out var literal))
        {
            return IsPublic(literal);
        }

        if (viaProxy)
        {
            return true;
        }

        IPAddress[] addresses;
        try
        {
            addresses = await resolve(trimmed, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            return true;
        }

        return addresses.Length == 0 || addresses.All(IsPublic);
    }

    /// <summary>Returns true when <paramref name="address"/> is a public unicast address.</summary>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return false;
        }

        return address.AddressFamily switch
        {
            AddressFamily.InterNetwork => IsPublicV4(address.GetAddressBytes()),
            AddressFamily.InterNetworkV6 => IsPublicV6(address),
            _ => false
        };
    }

    private static bool IsPublicV4(byte[] bytes)
    {
        var first = bytes[0];
        var second = bytes[1];
        return !(first == 0
            || first == 10
            || (first == 100 && second is >= 64 and <= 127)
            || (first == 169 && second == 254)
            || (first == 172 && second is >= 16 and <= 31)
            || (first == 192 && second == 168)
            || (first == 192 && second == 0 && bytes[2] == 0)
            || first >= 224);
    }

    private static bool IsPublicV6(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        if (bytes[0] == 0xfd && bytes[1] == 0xfe && bytes[2] == 0xdc && bytes[3] == 0xba && bytes[4] == 0x98 && bytes[5] == 0x76)
        {
            return true;
        }

        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast
            || address.IsIPv6UniqueLocal || address.Equals(IPAddress.IPv6None)
            || address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        // 64:ff9b::/96 embeds an IPv4 address; judge that address instead.
        if (bytes[0] == 0x00 && bytes[1] == 0x64 && bytes[2] == 0xff && bytes[3] == 0x9b
            && bytes[4..12].All(static b => b == 0))
        {
            return IsPublicV4(bytes[12..16]);
        }

        return true;
    }
}
