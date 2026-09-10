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

        var result = ClientIpResolver.ResolveClientIp(context);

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

        var result = ClientIpResolver.ResolveClientIp(context);

        Assert.NotNull(result);
        Assert.Equal(expectedIpV4, result.IpV4?.ToString());
    }
}
