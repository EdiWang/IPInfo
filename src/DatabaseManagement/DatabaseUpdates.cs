using IPInfo.Configuration;
using IPInfo.Providers;
using IPInfo.Services;
using Microsoft.Extensions.Options;
using System.Globalization;

namespace IPInfo.DatabaseManagement;

internal sealed record UpdateAttempt(UpdateResult Result, TimeSpan Delay);

internal sealed class DatabaseUpdates
{
    private readonly UpdateOptions _options;
    private readonly IpDatabaseProviderCollection _databases;
    private readonly DatabaseDownloader _downloader;
    private readonly TimeProvider _time;
    private readonly ILogger<DatabaseUpdates> _logger;
    private readonly SemaphoreSlim _slots;
    private readonly UpdateTarget[] _targets;

    public DatabaseUpdates(ProviderCatalog catalog, IOptions<IpInfoOptions> options,
        IpDatabaseProviderCollection databases, DatabaseDownloader downloader, TimeProvider time,
        ILogger<DatabaseUpdates> logger)
    {
        _options = options.Value.DatabaseUpdate;
        _databases = databases;
        _downloader = downloader;
        _time = time;
        _logger = logger;
        _slots = new SemaphoreSlim(_options.MaxConcurrentUpdates);
        _targets = catalog.Enabled.OrderBy(p => !p.Capabilities.HasFlag(Capability.Location))
            .SelectMany(p => p.Files.Where(f => f.IsManaged)
                .Select(f => new UpdateTarget(p.Id, f, p.AutoUpdate, catalog.DataDirectory))).ToArray();
    }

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
            if (target.Current is null || !File.Exists(target.Current.Path))
                target.Current = await ExistingAsync(target, linked.Token);

            var result = await _downloader.AcquireAsync(target, force, linked.Token);
            if (result == UpdateResult.Downloaded && target.Provider == ProviderIds.Qqwry)
                _databases.TryReloadAll(_logger);
            if (target.Failures > 0 || result == UpdateResult.Downloaded)
                _logger.LogInformation("Database {Database} update completed: {Result}", target.Key, result);
            target.Failures = 0;
            return new(result, interval);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            token.ThrowIfCancellationRequested();
            var remote = ex as RemoteFailure;
            var failures = ++target.Failures;
            var delay = RetryDelay(failures, target.Current is not null, interval, remote);
            if (failures == 1 || (failures & (failures - 1)) == 0)
                _logger.LogWarning("Database {Database} update failed ({Error}, HTTP {Status}), attempt {Attempt}. Retry in {Delay}",
                    target.Key, ex.GetType().Name, remote?.Status, failures, delay);
            return new(UpdateResult.Failed, delay);
        }
    }

    private async Task<DownloadState?> ExistingAsync(UpdateTarget target, CancellationToken token)
    {
        var provider = _databases.All.Single(p => p.Id == target.Provider);
        var active = provider.GetFileInfos().FirstOrDefault(info => info.IsAvailable &&
            (target.Provider != ProviderIds.Ip2Region || Path.GetDirectoryName(info.Path) == target.File.Directory));
        var path = active?.Path;
        if (path is null && File.Exists(target.Destination)) path = target.Destination;
        if (path is null || !File.Exists(path)) return null;

        try
        {
            var build = DownloadContent.Validate(target, path);
            var name = Path.GetFileNameWithoutExtension(path);
            var month = target.Monthly && DateTime.TryParseExact(name, "yyyy-MM",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? name : null;
            if (target.Monthly && month is null && build > 0)
                month = new DateTime(build, DateTimeKind.Utc).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            return new(path, await DownloadContent.HashAsync(path, null, token), month, Build: build);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            return null;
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
