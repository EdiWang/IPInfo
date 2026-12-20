using IPInfo.Configuration;
using IPInfo.Services;
using Microsoft.AspNetCore.Http;
using System.Net;
using Xunit;

namespace IPInfo.Tests;

public sealed class ClientIpResolverTests
{
    [Fact]
    public void ResolveClientIp_UsesLeftmostXForwardedForAddress()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Forwarded-For"] = "2001:db8::8, 10.0.0.1";
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.168.0.10");

        var result = new ClientIpResolver(new ProxyOptions { Mode = ProxyMode.TrustAll }).ResolveClientIp(context);

        Assert.NotNull(result);
        Assert.Equal(IPAddress.Parse("2001:db8::8"), result.Address);
        Assert.Null(result.IpV4);
        Assert.Equal(IPAddress.Parse("2001:db8::8"), result.IpV6);
    }

    [Theory]
    [InlineData("1.1.1.8, 10.0.0.1", "192.168.0.10", "1.1.1.8")]
    [InlineData("not-an-ip", "192.168.0.10", "192.168.0.10")]
    [InlineData(null, "::ffff:192.168.0.10", "192.168.0.10")]
    [InlineData("::ffff:192.168.0.10", null, "192.168.0.10")]
    [InlineData(null, "2001:db8::1", null)]
    public void ResolveClientIp_ResolvesIpv4(string? xForwardedFor, string? remoteIp, string? expectedIpV4)
    {
        var context = new DefaultHttpContext();
        if (xForwardedFor is not null)
        {
            context.Request.Headers["X-Forwarded-For"] = xForwardedFor;
        }

        if (remoteIp is not null)
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        }

        var result = new ClientIpResolver(new ProxyOptions { Mode = ProxyMode.TrustAll }).ResolveClientIp(context);

        Assert.NotNull(result);
        Assert.Equal(expectedIpV4, result.IpV4?.ToString());
    }

    [Theory]
    [InlineData("10.0.0.1", "1.1.1.1, 10.0.0.2", 5, "1.1.1.1")]
    [InlineData("10.0.0.1", "8.8.8.8, 1.1.1.1, 10.0.0.2", 5, "1.1.1.1")]
    [InlineData("10.0.0.1", "1.1.1.1, 10.0.0.2", 1, "10.0.0.2")]
    [InlineData("10.0.0.1", "1.1.1.1, bad, 10.0.0.2", 5, "10.0.0.2")]
    [InlineData("10.0.0.1", "1.1.1.1, , 10.0.0.2", 5, "10.0.0.2")]
    [InlineData("10.0.0.1", "1.1.1.1,", 5, "10.0.0.1")]
    [InlineData("10.0.0.1", "127.1", 5, "10.0.0.1")]
    [InlineData("10.0.1.1", "1.1.1.1", 5, "10.0.1.1")]
    [InlineData("::ffff:10.0.0.1", "2001:db8::8, ::ffff:10.0.0.2", 5, "2001:db8::8")]
    [InlineData("2001:db8::1", "::ffff:1.1.1.1, fd00::2", 2, "1.1.1.1")]
    [InlineData(null, "1.1.1.1", 5, null)]
    public void Trusted_StopsAtBoundary(string? peer, string header, int limit, string? expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = peer is null ? null : IPAddress.Parse(peer);
        context.Request.Headers["X-Forwarded-For"] = header;
        var resolver = new ClientIpResolver(new ProxyOptions
        {
            KnownProxies = ["2001:db8::1"],
            KnownNetworks = ["10.0.0.0/24", "fd00::/64"],
            ForwardLimit = limit
        });
        Assert.Equal(expected, resolver.ResolveClientIp(context)?.Address.ToString());
    }

    [Fact]
    public void MultipleHeaderLines_PreserveHopOrderAndMappedNetwork()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
        context.Request.Headers["X-Forwarded-For"] = new[] { "8.8.8.8, 1.1.1.1", "10.0.0.2" };
        var resolver = new ClientIpResolver(new ProxyOptions { KnownNetworks = ["::ffff:10.0.0.0/120"] });
        Assert.Equal("1.1.1.1", resolver.ResolveClientIp(context)?.Address.ToString());
    }

    [Fact]
    public void DefaultAndDisabled_IgnoreClaims()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        context.Request.Headers["X-Forwarded-For"] = "8.8.8.8";
        var disabled = new ProxyOptions { Mode = ProxyMode.Disabled, KnownProxies = ["127.0.0.1"] };
        foreach (var options in new[] { new ProxyOptions(), disabled })
            Assert.Equal(IPAddress.Loopback, new ClientIpResolver(options).ResolveClientIp(context)?.Address);
    }
}
