using IPInfo.Configuration;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.Globalization;

namespace IPInfo.Services;

internal sealed class IpDatabaseUpdater(
    IpDatabaseProviderCollection databases,
    IConfiguration configuration,
    IOptions<IpInfoOptions> settings,
    ILogger<IpDatabaseUpdater> logger) : BackgroundService
{
    private readonly TimeOnly _scheduleTime = GetScheduleTime(configuration, logger);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = settings.Value;
        var source = options.IpDatabases.Providers.Qqwry;
        if (!options.DatabaseUpdate.Enabled || !options.DatabaseUpdate.Automatic ||
            !source.Enabled || !source.AutoUpdate || source.Path is not null)
            return;

        await RunUpdateAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var nextRun = GetNextRun(DateTime.Now, _scheduleTime);
            logger.LogInformation("Next IP database update at {NextRun}", nextRun);

            while (DateTime.Now < nextRun)
            {
                var remaining = nextRun - DateTime.Now;
                if (remaining <= TimeSpan.Zero) break;
                await Task.Delay(remaining > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : remaining, stoppingToken);
            }

            await RunUpdateAsync(stoppingToken);
        }
    }

    internal static DateTime GetNextRun(DateTime now, TimeOnly scheduleTime)
    {
        var nextRun = now.Date.Add(scheduleTime.ToTimeSpan());
        return nextRun <= now ? nextRun.AddDays(1) : nextRun;
    }

    private async Task RunUpdateAsync(CancellationToken stoppingToken)
    {
        try
        {
            logger.LogInformation("Running IP database update");
            var start = new ProcessStartInfo("/bin/bash", "/app/update.sh")
            {
                UseShellExecute = false
            };
            start.Environment["DATA_DIR"] = settings.Value.IpDatabases.DataDirectory;
            if (settings.Value.IpDatabases.Providers.Qqwry.DownloadUrl is { } url)
                start.Environment["QQWRY_URL"] = url;
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the IP database updater.");

            try
            {
                await process.WaitForExitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { } // The process exited before cancellation was handled.
                throw;
            }

            if (process.ExitCode == 0)
            {
                logger.LogInformation("IP database update finished");
            }
            else
            {
                logger.LogError("IP database update failed with exit code {ExitCode}", process.ExitCode);
            }

            databases.TryReloadAll(logger);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "IP database update failed");
        }
    }

    private static TimeOnly GetScheduleTime(IConfiguration configuration, ILogger logger)
    {
        var configuredTime = configuration["SCHEDULE_TIME"] ?? "03:00";
        if (TimeOnly.TryParseExact(configuredTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            return time;
        }

        logger.LogWarning("Invalid SCHEDULE_TIME value {ScheduleTime}; using 03:00", configuredTime);
        return new TimeOnly(3, 0);
    }
}
