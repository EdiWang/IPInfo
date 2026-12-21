using IPInfo.Services;
using System.Net.Sockets;
using Xunit;

namespace IPInfo.Tests;

public sealed class DbAvailabilityLogStateTests
{
    [Fact]
    public void TryMarkUnavailable_ReturnsTrueOnlyForFirstUnavailableRequestUntilAvailable()
    {
        var state = new DbAvailabilityLogState();

        Assert.True(state.TryMarkUnavailable(AddressFamily.InterNetwork));
        Assert.False(state.TryMarkUnavailable(AddressFamily.InterNetwork));

        Assert.False(state.TryMarkRecovered(AddressFamily.InterNetworkV6));
        Assert.False(state.TryMarkUnavailable(AddressFamily.InterNetwork));
        Assert.True(state.TryMarkRecovered(AddressFamily.InterNetwork));
        Assert.False(state.TryMarkRecovered(AddressFamily.InterNetwork));

        Assert.True(state.TryMarkUnavailable(AddressFamily.InterNetwork));
    }
}
