using IPInfo.Configuration;
using IPInfo.Providers;
using IPInfo.Services;
using Microsoft.Extensions.Options;

namespace IPInfo.DatabaseManagement;

internal sealed record UpdateAttempt(UpdateResult Result, TimeSpan Delay);

internal sealed class DatabaseUpdates
{
    private readonly UpdateOptions _options;
    private readonly OperationMetrics? _metrics;
    private readonly DatabaseDownloader _downloader;
    private readonly TimeProvider _time;
    private readonly ILogger<DatabaseUpdates> _logger;
    private readonly SemaphoreSlim _slots;
    private readonly UpdateTarget[] _targets;

    public DatabaseUpdates(ProviderCatalog catalog, IOptions<IpInfoOptions> options,
        IpDatabaseProviderCollection databases, DatabaseDownloader downloader, TimeProvider time,
        ILogger<DatabaseUpdates> logger, OperationMetrics? metrics = null)
    {
        _metrics = metrics;
        _options = options.Value.DatabaseUpdate;
        _downloader = downloader;
        _time = time;
        _logger = logger;
        _slots = new SemaphoreSlim(_options.MaxConcurrentUpdates);
        _targets = catalog.Enabled.OrderBy(p => !p.Capabilities.HasFlag(Capability.Location))
            .SelectMany(p => p.Files.Where(f => f.IsManaged)
                .Select(f => new UpdateTarget(p.Id, f, p.AutoUpdate, databases.Storage[f]))).ToArray();
    }

    public bool IsRunning(string key) => _targets.Any(t => t.Key == key && t.Gate.CurrentCount == 0);

    public IEnumerable<string> AutomaticKeys => _options.Enabled && _options.Automatic
        ? _targets.Where(t => t.Automatic).Select(t => t.Key) : [];

    public async Task<UpdateAttempt> RunAsync(string key, bool automatic, bool force, CancellationToken token)
    {
        var target = _targets.FirstOrDefault(t => t.Key == key);
        if (!_options.Enabled || target is null || automatic && (!_options.Automatic || !target.Automatic))
            return new(UpdateResult.Denied, TimeSpan.Zero);

        if (!await target.Gate.WaitAsync(0, token))
            return new(UpdateResult.Busy, TimeSpan.FromMinutes(1));
        try
        {
            await _slots.WaitAsync(token);
            try
            {
                // A released slot can win the race with cancellation of a queued waiter.
                token.ThrowIfCancellationRequested();
                return await UpdateAsync(target, force, token);
            }
            finally
            {
                _slots.Release();
            }
        }
        finally
        {
            target.Gate.Release();
        }
    }

    private async Task<UpdateAttempt> UpdateAsync(UpdateTarget target, bool force, CancellationToken token)
    {
        var interval = TimeSpan.FromHours(_options.DefaultIntervalHours);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10), _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, token);
            target.Current = target.Database.Current;
            if (target.Current is not null && !File.Exists(target.Current.Path))
                target.Current = null;

            var result = await _downloader.AcquireAsync(target, force || target.Database.Metadata.RepairNeeded ||
                target.Current is not null && !target.Database.IsAvailable, linked.Token);
            if (result == UpdateResult.Unchanged)
                target.Database.RecordCheck(target.Current, 0);
            if (target.Failures > 0 || result == UpdateResult.Downloaded)
                _logger.LogInformation("Database {Database} update completed: {Result}", target.Key, result);
            target.Failures = 0;
            return new(result, interval);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            token.ThrowIfCancellationRequested();
            var remote = ex as RemoteFailure;
            _metrics?.UpdateFailed(target.Key);
            var failures = ++target.Failures;
            target.Database.RecordCheck(null, failures);
            var delay = RetryDelay(failures, target.Database.IsAvailable, interval, remote);
            if (failures == 1 || (failures & (failures - 1)) == 0)
                _logger.LogWarning("Database {Database} update failed ({Error}, HTTP {Status}), attempt {Attempt}. Retry in {Delay}",
                    target.Key, ex.GetType().Name, remote?.Status, failures, delay);
            return new(UpdateResult.Failed, delay);
        }
    }

    internal static TimeSpan RetryDelay(int failure, bool warm, TimeSpan interval, RemoteFailure? error)
    {
        var delay = warm ? failure switch
        {
            1 => TimeSpan.FromHours(1),
            2 => TimeSpan.FromHours(6),
            3 => TimeSpan.FromHours(12),
            _ => interval
        } : TimeSpan.FromMinutes(failure switch { 1 => 1, 2 => 5, 3 => 15, 4 => 30, _ => 60 });
        if (error?.Status is 400 or 401 or 403 or 404 or 410 && delay < interval)
            delay = interval;
        delay *= 0.9 + Random.Shared.NextDouble() * 0.2;
        return error?.RetryAfter is { } minimum && minimum > delay ? minimum : delay;
    }
}
