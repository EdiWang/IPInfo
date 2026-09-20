using IPInfo.Services;
using Xunit;

namespace IPInfo.Tests;

public sealed class IpDatabaseUpdaterTests
{
    [Fact]
    public void GetNextRun_SchedulesTodayOrTomorrow()
    {
        var date = new DateTime(2026, 9, 20);
        var time = new TimeOnly(3, 0);

        Assert.Equal(date.AddHours(3), IpDatabaseUpdater.GetNextRun(date.AddHours(2), time));
        Assert.Equal(date.AddDays(1).AddHours(3), IpDatabaseUpdater.GetNextRun(date.AddHours(3), time));
    }
}
