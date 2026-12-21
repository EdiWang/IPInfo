using IPInfo.Configuration;
using Microsoft.Extensions.Options;
using IPInfo.Providers;
using System.Net.Sockets;

namespace IPInfo.Services;

// The container owns this singleton. Capability lists are views over the same readers.
internal sealed class IpDatabaseProviderCollection : IDisposable
{
    public IReadOnlyList<IDatabaseProvider> All { get; }
    public IReadOnlyList<ILocationProvider> Locations { get; }

    internal DatabaseStorage Storage { get; }

    public IpDatabaseProviderCollection(ProviderCatalog catalog, ILoggerFactory loggers,
        IOptions<IpInfoOptions>? options = null, TimeProvider? time = null)
    {
        Storage = new(options?.Value.DatabaseUpdate ?? new(), time ?? TimeProvider.System);
        var providers = new List<IDatabaseProvider>();
        try
        {
            foreach (var definition in catalog.Enabled)
            {
                providers.Add(definition.Id switch
                {
                    ProviderIds.City => new DbIpCityProvider(definition, loggers.CreateLogger<DbIpCityProvider>(), Storage),
                    ProviderIds.Asn => new DbIpAsnProvider(definition, loggers.CreateLogger<DbIpAsnProvider>(), Storage),
                    ProviderIds.Ip2Region => new Ip2RegionProvider(definition, loggers.CreateLogger<Ip2RegionProvider>(), Storage),
                    ProviderIds.Qqwry => new QqwryDbProvider(
                        definition.Files.Single(),
                        loggers.CreateLogger<QqwryDbProvider>(), Storage),
                    _ => throw new InvalidOperationException($"Unsupported provider '{definition.Id}'.")
                });
            }
        }
        catch
        {
            foreach (var reader in providers.OfType<IDisposable>()) reader.Dispose();
            throw;
        }

        All = providers.AsReadOnly();
        Locations = providers.OfType<ILocationProvider>().ToArray();
    }

    public bool HasAnyAvailable => HasAvailableLocation(AddressFamily.InterNetwork) ||
                                   HasAvailableLocation(AddressFamily.InterNetworkV6);

    public bool HasAvailableLocation(AddressFamily family) =>
        Locations.Any(provider => provider.IsAvailableFor(family));
    public bool AreAllAvailable => All.Count > 0 && GetFileInfos().All(file => file.IsAvailable);

    public IReadOnlyList<DbFileInfo> GetFileInfos() =>
        All.SelectMany(provider => provider.GetFileInfos()).ToArray();

    public void Dispose()
    {
        foreach (var reader in All.OfType<IDisposable>()) reader.Dispose();
    }
}
