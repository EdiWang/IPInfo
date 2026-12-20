using IPInfo.Services;
using System.Text.Json;

namespace IPInfo.Providers;

// A file owns its reader independently of other address families and providers.
internal sealed class LocalDatabase<T> : IDisposable where T : class, IDisposable
{
    private readonly ReaderWriterLockSlim _gate = new();
    private readonly DbFileInfo _info;
    private T? _reader;

    public bool IsAvailable => Volatile.Read(ref _reader) is not null;
    public DbFileInfo Info => _info with { IsAvailable = IsAvailable };

    public LocalDatabase(DatabaseFile file, string extension, Func<string, T> open, ILogger logger)
    {
        var path = file.FixedPath ?? Path.Combine(file.Directory, "current" + extension);
        try
        {
            if (file.IsManaged)
                path = ResolveCurrent(file.Directory, extension);

            var info = new FileInfo(path);
            _info = new(path, info.Length, info.LastWriteTimeUtc, false);
            _reader = open(path);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Third-party decoders can throw different exceptions for corrupt inputs.
            _info ??= new(path, 0, DateTime.MinValue, false);
            logger.LogWarning("Unable to load {File} ({ErrorType}). Other databases remain active.",
                Path.GetFileName(path), ex.GetType().Name);
        }
    }

    private static string ResolveCurrent(string directory, string extension)
    {
        using var stream = File.OpenRead(Path.Combine(directory, "metadata.json"));
        using var metadata = JsonDocument.Parse(stream);
        var name = metadata.RootElement.GetProperty("currentFile").GetString();
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid managed database file name.");

        return Path.Combine(directory, name);
    }

    public TResult Read<TResult>(Func<T, TResult> lookup)
    {
        _gate.EnterReadLock();
        try
        {
            return lookup(_reader ?? throw new InvalidOperationException("Database unavailable."));
        }
        finally
        {
            _gate.ExitReadLock();
        }
    }

    public void Dispose()
    {
        _gate.EnterWriteLock();
        try
        {
            Interlocked.Exchange(ref _reader, null)?.Dispose();
        }
        finally
        {
            _gate.ExitWriteLock();
        }
    }
}
