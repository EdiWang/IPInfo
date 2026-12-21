using IPInfo.Providers;
using System.Net.Sockets;

namespace IPInfo.DatabaseManagement;

internal sealed record DownloadState(string Path, string Sha256, string? Version = null,
    string? ETag = null, DateTimeOffset? Modified = null, long Build = 0);

internal sealed class UpdateTarget(string id, DatabaseFile file, bool automatic, string dataRoot)
{
    public string Provider { get; } = id;
    public DatabaseFile File { get; } = file;
    public bool Automatic { get; } = automatic;
    public bool Monthly => Provider is ProviderIds.City or ProviderIds.Asn;
    public string Key => Provider == ProviderIds.Ip2Region
        ? File.Family == AddressFamily.InterNetwork ? "ip2region-v4" : "ip2region-v6"
        : Provider;

    // Version publication and live reader replacement belong to the storage layer.
    // Only the existing QQWry reader already consumes a replaceable file.
    public string Destination { get; } = id == ProviderIds.Qqwry
        ? Path.Combine(dataRoot, "qqwry.dat")
        : Path.Combine(file.Directory, "incoming", id == ProviderIds.Ip2Region ? "candidate.xdb" : "candidate.mmdb");

    public DownloadState? Current { get; set; }
    public int Failures { get; set; }
    public SemaphoreSlim Gate { get; } = new(1, 1);
}

internal enum UpdateResult { Downloaded, Unchanged, Failed, Denied, Busy }

internal sealed class RemoteFailure(int status, TimeSpan? retryAfter, bool metadata) : Exception
{
    public bool Metadata { get; } = metadata;
    public int Status { get; } = status;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}
