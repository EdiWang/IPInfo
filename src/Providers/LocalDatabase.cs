using IPInfo.Configuration;
using IPInfo.DatabaseManagement;
using IPInfo.Services;

namespace IPInfo.Providers;

internal sealed record FileSnapshot(bool Available, long? SizeBytes, DateTimeOffset? PublishedUtc,
    bool? Stale, DatabaseMetadata Metadata);

internal interface ILocalDatabase
{
    DownloadState? Current { get; }
    DatabaseMetadata Metadata { get; }
    bool IsAvailable { get; }
    FileSnapshot Snapshot();
    void Activate(DownloadState candidate);
    void RecordCheck(DownloadState? state, int failures);
}

internal sealed class DatabaseStorage(UpdateOptions options, TimeProvider time)
{
    private readonly Dictionary<DatabaseFile, ILocalDatabase> _files = [];
    public ILocalDatabase this[DatabaseFile file] => _files[file];

    public LocalDatabase<T> Open<T>(string provider, DatabaseFile file, string extension,
        Func<string, T> open, ILogger logger) where T : class
    {
        var database = new LocalDatabase<T>(file, extension, open, logger, provider, options, time);
        _files.Add(file, database);
        return database;
    }
}

internal sealed class LocalDatabase<T> : ILocalDatabase, IDisposable where T : class
{
    private sealed class Generation(T reader, DbFileInfo info, long build, DateTimeOffset? published) : IDisposable
    {
        public T Reader => reader;
        public DbFileInfo Info => info;
        public long Build => build;
        public DateTimeOffset? Published => published;
        public int Users;
        public bool Warned;
        public void Dispose() => (reader as IDisposable)?.Dispose();
    }

    private readonly object _sync = new();
    private readonly object _writer = new();
    private readonly Func<string, T> _open;
    private readonly ILogger _logger;
    private readonly string _provider;
    private readonly VersionStore _store;
    private readonly bool _managed;
    private readonly UpdateOptions _options;
    private readonly TimeProvider _time;
    private readonly DbFileInfo _missing;
    private Generation? _active;
    private bool _disposed;

    public DownloadState? Current { get; private set; }
    public DatabaseMetadata Metadata { get; private set; } = new();
    public bool IsAvailable { get { lock (_sync) return Usable(_active); } }
    public FileSnapshot Snapshot()
    {
        lock (_sync)
        {
            var available = Usable(_active, out var stale);
            return new(available, _active?.Info.SizeBytes, _active?.Published, stale, Metadata);
        }
    }

    public DbFileInfo Info
    {
        get
        {
            lock (_sync) return _active is null ? _missing : _active.Info with { IsAvailable = Usable(_active) };
        }
    }

    public LocalDatabase(DatabaseFile file, string extension, Func<string, T> open, ILogger logger,
        string provider, UpdateOptions options, TimeProvider time)
    {
        _open = open;
        _provider = provider;
        _logger = logger;
        _managed = file.IsManaged;
        _store = new(provider, file, extension, logger);
        _options = options;
        _time = time;
        _missing = new(file.FixedPath ?? Path.Combine(file.Directory, "current" + extension), 0, DateTime.MinValue, false);
        try
        {
            if (file.FixedPath is { } path)
            {
                _active = Prepare(path, null);
            }
            else Restore();
            Usable(_active);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning("Unable to load {Provider} ({ErrorType}). Other databases remain active.",
                provider, ex.GetType().Name);
        }
    }

    private Generation Prepare(string path, DateTimeOffset? published)
    {
        var info = new FileInfo(path);
        var details = new DbFileInfo(path, info.Length, info.LastWriteTimeUtc, true);
        var reader = _open(path);
        try
        {
            var build = reader switch
            {
                MaxMind.GeoIP2.DatabaseReader mmdb => mmdb.Metadata.BuildDate.Ticks,
                IP2Region.Net.XDB.Searcher => DownloadContent.XdbBuild(path),
                _ => 0
            };
            return new(reader, details, build, VersionStore.Publication(_provider, build, null) ?? published);
        }
        catch
        {
            (reader as IDisposable)?.Dispose();
            throw;
        }
    }

    private void Restore()
    {
        _store.Maintain(_store.CleanInterruptedWrites);
        var saved = Metadata = _store.Load();
        var names = new[] { saved.CurrentFile, saved.PreviousFile }.Concat(_store.Versions()).OfType<string>().Distinct();
        string? previous = null;
        foreach (var name in names)
        {
            try
            {
                // A newer file without a committed pointer is an interrupted publication.
                if (saved.CurrentFile is { } committed && name != committed && name != saved.PreviousFile &&
                    _store.IsNewer(name, committed)) continue;
                var state = _store.Inspect(name, saved, validatePrevious: Current is not null);
                if (Current is not null)
                {
                    previous = name;
                    break;
                }
                var restored = _store.Describe(state, null, name == saved.CurrentFile ? saved.InstalledUtc : null);
                // The release tag can change even when QQWry bytes are identical.
                var published = name == saved.CurrentFile && saved.Sha256 == state.Sha256
                    ? saved.PublishedUtc ?? restored.PublishedUtc : restored.PublishedUtc;
                _active = Prepare(state.Path, published);
                Current = state with { Build = _active.Build };
                var fallback = saved.CurrentFile is not null && name != saved.CurrentFile;
                if (fallback)
                    _logger.LogWarning("Recovered {Provider} from a previous version. Repair pending.", saved.Provider);
                Metadata = restored with
                {
                    PublishedUtc = _active.Published,
                    LastCheckUtc = saved.LastCheckUtc, LastSuccessfulCheckUtc = saved.LastSuccessfulCheckUtc,
                    ConsecutiveFailures = saved.ConsecutiveFailures, RepairNeeded = fallback || saved.RepairNeeded
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning("Rejected stored {Provider} version ({Error}).", saved.Provider, ex.GetType().Name);
            }
        }
        if (Current is null) return;
        Metadata = Metadata with { PreviousFile = previous };
        _store.Maintain(() =>
        {
            if (Metadata != saved) _store.Save(Metadata);
            _store.Prune(Metadata);
        });
    }

    public void Activate(DownloadState candidate)
    {
        if (!_managed) throw new InvalidOperationException("Fixed file.");
        lock (_writer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var now = _time.GetUtcNow();
            var state = _store.PublishFile(candidate, now);
            Generation? next = null;
            DatabaseMetadata metadata;
            try
            {
                var previous = Current is null ? null : File.Exists(Current.Path) ? Metadata.CurrentFile : Metadata.PreviousFile;
                metadata = _store.Describe(state, previous, now) with
                {
                    LastCheckUtc = now, LastSuccessfulCheckUtc = now
                };
                next = Prepare(state.Path, metadata.PublishedUtc);
                _store.Save(metadata);
            }
            catch
            {
                next?.Dispose();
                _store.Maintain(() => File.Delete(state.Path));
                throw;
            }
            Current = state;
            Swap(next, metadata);
            _store.Maintain(() => _store.Prune(metadata));
        }
    }

    public void RecordCheck(DownloadState? state, int failures)
    {
        if (!_managed) throw new InvalidOperationException("Fixed file.");
        lock (_writer)
        {
            var now = _time.GetUtcNow();
            Metadata = Metadata with { LastCheckUtc = now, ConsecutiveFailures = failures };
            if (failures == 0 && state is not null)
            {
                Current = state;
                Metadata = Metadata with
                {
                    Version = state.Version ?? Metadata.Version, LastSuccessfulCheckUtc = now,
                    ETag = state.ETag, LastModified = state.Modified, RepairNeeded = false
                };
            }
            _store.Maintain(() => _store.Save(Metadata));
        }
    }

    private bool Usable(Generation? value) => Usable(value, out _);

    private bool Usable(Generation? value, out bool? stale)
    {
        stale = null;
        if (value is null) return false;
        if (value.Published is not { } date) return true;
        var age = (_time.GetUtcNow() - date).TotalDays;
        var expired = age >= _options.MaxAgeDays;
        stale = expired || age >= (_options.StaleWarningDays ?? 90);
        if (!value.Warned && stale.Value)
        {
            value.Warned = true;
            _logger.LogWarning("Database {Provider} published {Publication} is stale. Expired: {Expired}",
                _provider, date, expired);
        }
        return !expired;
    }

    public TResult Read<TResult>(Func<T, TResult> lookup)
    {
        Generation snapshot;
        lock (_sync)
        {
            if (!Usable(_active)) throw new InvalidOperationException("Database unavailable.");
            snapshot = _active!;
            snapshot.Users++;
        }
        try { return lookup(snapshot.Reader); }
        finally
        {
            lock (_sync)
                if (--snapshot.Users == 0) Monitor.PulseAll(_sync);
        }
    }

    private void Swap(Generation? next, DatabaseMetadata? metadata = null)
    {
        Generation? old;
        lock (_sync)
        {
            old = _active;
            _active = next;
            if (metadata is not null) Metadata = metadata;
            // New lookups can enter immediately while the retiring generation drains.
            while (old is { Users: > 0 }) Monitor.Wait(_sync);
        }
        old?.Dispose();
    }

    public void Dispose()
    {
        lock (_writer)
        {
            _disposed = true;
            Swap(null);
        }
    }
}
