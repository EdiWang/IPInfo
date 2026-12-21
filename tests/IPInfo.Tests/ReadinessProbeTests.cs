using IPInfo.Commands;
using System.Net;
using Xunit;

namespace IPInfo.Tests;

public sealed class ReadinessProbeTests
{
    [Theory]
    [InlineData(HttpStatusCode.OK, 0)]
    [InlineData(HttpStatusCode.Redirect, 1)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 1)]
    [InlineData(HttpStatusCode.InternalServerError, 1)]
    public async Task Probe_RequiresReadyResponse(HttpStatusCode status, int expected)
    {
        using var http = new FakeHttp
        {
            Respond = (_, _) => Task.FromResult(new HttpResponseMessage(status))
        };
        using var client = http.CreateClient("probe");
        Assert.Equal(expected, await ReadinessProbe.CheckAsync(client));
        Assert.Equal("http://127.0.0.1:8080/health/ready", Assert.Single(http.Requests));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Probe_FailsWhenHostIsUnreachableOrSlow(bool timeout)
    {
        using var http = new FakeHttp
        {
            Respond = (_, _) => throw (timeout ? new TaskCanceledException() : new HttpRequestException())
        };
        using var client = http.CreateClient("probe");
        Assert.Equal(1, await ReadinessProbe.CheckAsync(client));
    }
}
