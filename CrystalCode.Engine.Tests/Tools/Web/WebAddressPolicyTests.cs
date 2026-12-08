using System.Net;

using CrystalCode.Engine.Tools.Web;

using Xunit;

namespace CrystalCode.Engine.Tests.Tools.Web;

public sealed class WebAddressPolicyTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.1.2.3")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::1")]
    [InlineData("::")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::a00:1")]
    public void IsPublic_RefusesLocalAndPrivateAddresses(string text) =>
        Assert.False(WebAddressPolicy.IsPublic(IPAddress.Parse(text)));

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("8.8.8.8")]
    [InlineData("172.15.0.1")]
    [InlineData("172.32.0.1")]
    [InlineData("100.63.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("198.18.0.2")]
    [InlineData("198.19.255.254")]
    [InlineData("fdfe:dcba:9876::1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    public void IsPublic_AllowsPublicAddresses(string text) =>
        Assert.True(WebAddressPolicy.IsPublic(IPAddress.Parse(text)));

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("[::1]", false)]
    [InlineData("8.8.8.8", true)]
    public async Task IsPublicHostAsync_JudgesALiteralWithoutResolving(string host, bool expected)
    {
        var result = await WebAddressPolicy.IsPublicHostAsync(
            host,
            viaProxy: false,
            (_, _) => throw new InvalidOperationException("A literal must not be resolved."),
            CancellationToken.None);

        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task IsPublicHostAsync_RefusesANameThatResolvesToAPrivateAddress()
    {
        var result = await WebAddressPolicy.IsPublicHostAsync(
            "rebind.example",
            viaProxy: false,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34"), IPAddress.Parse("10.0.0.7") }),
            CancellationToken.None);

        Assert.False(result);
    }

    [Fact]
    public async Task IsPublicHostAsync_AllowsANameThatResolvesOnlyToPublicAddresses()
    {
        var result = await WebAddressPolicy.IsPublicHostAsync(
            "example.com",
            viaProxy: false,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }),
            CancellationToken.None);

        Assert.True(result);
    }

    [Fact]
    public async Task IsPublicHostAsync_AllowsAFakeIpAnswer()
    {
        // Fake-IP DNS (Clash, sing-box, Surge) answers every name from 198.18.0.0/15.
        var result = await WebAddressPolicy.IsPublicHostAsync(
            "example.com",
            viaProxy: false,
            (_, _) => Task.FromResult(new[] { IPAddress.Parse("198.18.0.37") }),
            CancellationToken.None);

        Assert.True(result);
    }

    [Fact]
    public async Task IsPublicHostAsync_ThroughAProxy_DoesNotTrustALocalLookup()
    {
        var result = await WebAddressPolicy.IsPublicHostAsync(
            "example.com",
            viaProxy: true,
            (_, _) => throw new InvalidOperationException("The proxy resolves the name; do not look it up here."),
            CancellationToken.None);

        Assert.True(result);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.169.254")]
    [InlineData("10.0.0.1")]
    public async Task IsPublicHostAsync_ThroughAProxy_StillRefusesAPrivateLiteral(string host)
    {
        var result = await WebAddressPolicy.IsPublicHostAsync(
            host,
            viaProxy: true,
            (_, _) => throw new InvalidOperationException("A literal must not be resolved."),
            CancellationToken.None);

        Assert.False(result);
    }
}
