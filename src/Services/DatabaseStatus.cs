using IPInfo.Configuration;
using IPInfo.DatabaseManagement;
using IPInfo.Providers;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using System.Diagnostics.Metrics;
using System.Net.Sockets;

namespace IPInfo.Services;

internal sealed record PublicDatabase(string Provider, string Type, int[] IpVersions, bool Available,
    string? Version, long? SizeBytes, bool Automatic, bool? Stale, DateTimeOffset? PublishedUtc,
    DateTimeOffset? InstalledUtc, DateTimeOffset? LastCheckUtc, DateTimeOffset? LastSuccessfulCheckUtc,
    DateTimeOffset? LastUpdateUtc, string Source, string? License, string Attribution);

internal sealed class DatabaseStatus(ProviderCatalog catalog, IpDatabaseProviderCollection readers,
    IOptions<IpInfoOptions> options, ILogger<DatabaseStatus> logger)
{
    private readonly ReadinessOptions _requirements = options.Value.HealthChecks;
    private readonly UpdateOptions _updates = options.Value.DatabaseUpdate;
    private readonly HashSet<string> _locations = catalog.Enabled
        .Where(p => p.Capabilities.HasFlag(Capability.Location)).Select(p => p.Id).ToHashSet();
    private int _lastStatus = -1;

    public (HealthStatus Status, PublicDatabase[] Databases) Read()
    {
        var databases = catalog.Enabled.SelectMany(provider =>
            provider.Files.Select(file => Describe(provider, file))).ToArray();
        var locations = databases.Where(d => d.Available && _locations.Contains(d.Provider)).ToArray();
        var ready = locations.Length > 0 &&
            _requirements.RequiredProviders.All(id => databases.Where(d => d.Provider == id).All(d => d.Available)) &&
            _requirements.RequiredIpVersions.All(version => locations.Any(d => d.IpVersions.Contains(version)));
        var status = !ready ? HealthStatus.Unhealthy :
            databases.All(d => d.Available) ? HealthStatus.Healthy : HealthStatus.Degraded;
        if (Interlocked.Exchange(ref _lastStatus, (int)status) != (int)status)
            logger.LogInformation("Database readiness changed to {Status}.", status);
        return (status, databases);
    }

    public object PublicInfo()
    {
        var report = Read();
        return new { status = report.Status.ToString(), databases = report.Databases };
    }

    private PublicDatabase Describe(ProviderDefinition provider, DatabaseFile file)
    {
        var snapshot = readers.Storage[file].Snapshot();
        var meta = snapshot.Metadata;
        int[] versions = file.Family switch
        {
            AddressFamily.InterNetwork => [4],
            AddressFamily.InterNetworkV6 => [6],
            _ => [4, 6]
        };
        // Only publish catalog links. Operator paths and mirror URLs are private.
        var (type, source, license, attribution) = provider.Id switch
        {
            ProviderIds.City => ("mmdb", "https://db-ip.com/db/download/ip-to-city-lite", "CC BY 4.0", "IP Geolocation by DB-IP"),
            ProviderIds.Asn => ("mmdb", "https://db-ip.com/db/download/ip-to-asn-lite", "CC BY 4.0", "IP Geolocation by DB-IP"),
            ProviderIds.Ip2Region => ("xdb", "https://github.com/lionsoul2014/ip2region", null, "ip2region"),
            ProviderIds.Qqwry => ("dat", "https://github.com/metowolf/qqwry.dat", null, "QQWry"),
            _ => throw new InvalidOperationException("Unknown database provider.")
        };
        return new(provider.Id, type, versions, snapshot.Available, snapshot.SizeBytes.HasValue ? meta.Version : null, snapshot.SizeBytes,
            _updates.Enabled && _updates.Automatic && provider.AutoUpdate && file.IsManaged,
            snapshot.Stale, snapshot.PublishedUtc, meta.InstalledUtc, meta.LastCheckUtc,
            meta.LastSuccessfulCheckUtc, meta.LastUpdateUtc, source, license, attribution);
    }

    public IEnumerable<Measurement<int>> Measurements()
    {
        foreach (var provider in catalog.Enabled)
        foreach (var file in provider.Files)
            yield return new(readers.Storage[file].IsAvailable ? 1 : 0,
                new KeyValuePair<string, object?>("database", UpdateTarget.FileKey(provider.Id, file)));
    }
}
