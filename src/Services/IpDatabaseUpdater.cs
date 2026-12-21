using IPInfo.DatabaseManagement;

namespace IPInfo.Services;

internal sealed class IpDatabaseUpdater(DatabaseUpdates updates, TimeProvider time) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(updates.AutomaticKeys.Select(key => ScheduleAsync(key, stoppingToken)));

    private async Task ScheduleAsync(string key, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var attempt = await updates.RunAsync(key, automatic: true, force: false, token);
            if (attempt.Result == UpdateResult.Denied) return;
            var remaining = attempt.Delay;
            // Timer limits are shorter than a large Retry-After value.
            while (remaining > TimeSpan.Zero)
            {
                var slice = remaining > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : remaining;
                await Task.Delay(slice, time, token);
                remaining -= slice;
            }
        }
    }
}
