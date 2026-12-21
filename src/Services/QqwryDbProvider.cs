using IPInfo.Providers;
using System.Net;
using System.Net.Sockets;

namespace IPInfo.Services;

internal sealed class QqwryDbProvider : ICombinedProvider, IDisposable
{
    internal const long MinValidFileSizeBytes = 1024 * 1024;
    private readonly LocalDatabase<QqwryDb> _database;
    public string Id => ProviderIds.Qqwry;
    public bool Supports(AddressFamily family) => family == AddressFamily.InterNetwork;
    public bool IsAvailableFor(AddressFamily family) => Supports(family) && IsAvailable;
    public bool IsAvailable => _database.IsAvailable;

    public QqwryDbProvider(string path, ILogger<QqwryDbProvider> logger)
        : this(new(Path.GetDirectoryName(path)!, path, null, AddressFamily.InterNetwork),
            logger, new(new(), TimeProvider.System)) { }

    public QqwryDbProvider(DatabaseFile file, ILogger logger, DatabaseStorage storage)
    {
        _database = storage.Open(Id, file, ".dat", Open, logger);
    }

    internal static QqwryDb Open(string path)
    {
        if (new FileInfo(path).Length < MinValidFileSizeBytes) throw new InvalidDataException();
        var db = new QqwryDb(path);
        db.ValidateIndex();
        db.Query(IPAddress.Parse("8.8.8.8"));
        return db;
    }

    public IpLocation Query(IPAddress ip) => _database.Read(db => db.Query(ip));
    public IReadOnlyList<DbFileInfo> GetFileInfos() => [_database.Info];
    public void Dispose() => _database.Dispose();

    public ProviderRecord LookupBoth(IPAddress address)
    {
        if (!Supports(address.AddressFamily))
            throw new NotSupportedException("QQWry only supports IPv4.");

        var location = Query(address);
        return new ProviderRecord(
            location.Country.Length == 0 ? null : new LocationRecord { UnstructuredLocation = location.Country },
            location.Area.Length == 0 ? null : new NetworkRecord(Isp: location.Area));
    }
}

public record DbFileInfo(string Path, long SizeBytes, DateTime LastUpdatedUtc, bool IsAvailable);
