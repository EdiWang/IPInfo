using IPInfo.Providers;
using System.Net.Sockets;

namespace IPInfo.DatabaseManagement;

internal sealed record DownloadState(string Path, string Sha256, string? Version = null,
    string? ETag = null, DateTimeOffset? Modified = null, long Build = 0);

internal sealed class UpdateTarget(string id, DatabaseFile file, bool automatic, ILocalDatabase database)
{
    public string Provider { get; } = id;
    public DatabaseFile File { get; } = file;
    public bool Automatic { get; } = automatic;
    public bool Monthly => Provider is ProviderIds.City or ProviderIds.Asn;
    public string Key => FileKey(Provider, File);
    public static string FileKey(string provider, DatabaseFile file) => provider == ProviderIds.Ip2Region
        ? file.Family == AddressFamily.InterNetwork ? "ip2region-v4" : "ip2region-v6"
        : provider;

    public ILocalDatabase Database { get; } = database;
    public DownloadState? Current { get; set; } = database.Current;
    public int Failures { get; set; } = database.Metadata.ConsecutiveFailures;
    public SemaphoreSlim Gate { get; } = new(1, 1);
}

internal enum UpdateResult { Downloaded, Unchanged, Failed, Denied, Busy }

internal sealed class RemoteFailure(int status, TimeSpan? retryAfter, bool metadata) : Exception
{
    public bool Metadata { get; } = metadata;
    public int Status { get; } = status;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
