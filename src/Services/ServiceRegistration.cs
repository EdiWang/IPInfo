using IPInfo.Configuration;
using IPInfo.Providers;

namespace IPInfo.Services;

internal static class ServiceRegistration
{
    public static IServiceCollection AddIpInfoServices(this IServiceCollection services)
    {
        services.AddIpInfoConfiguration();
        services.AddSingleton<IReadOnlyList<IDatabaseProvider>>(sp =>
        {
            // The current HTTP implementation can serve QQWry until the new readers are connected.
            var catalog = sp.GetRequiredService<ProviderCatalog>();
            var qqwry = catalog.Enabled.SingleOrDefault(provider => provider.Id == ProviderIds.Qqwry);
            if (qqwry is null) return [];

            var file = qqwry.Files.Single();
            var path = file.FixedPath ?? Path.Combine(catalog.DataDirectory, "qqwry.dat");
            return [new QqwryDbProvider(path, sp.GetRequiredService<ILogger<QqwryDbProvider>>())];
        });
        services.AddSingleton<IReadOnlyList<ILocationProvider>>(sp =>
            sp.GetRequiredService<IReadOnlyList<IDatabaseProvider>>().OfType<ILocationProvider>().ToArray());
        services.AddSingleton<IReadOnlyList<INetworkProvider>>(sp =>
            sp.GetRequiredService<IReadOnlyList<IDatabaseProvider>>().OfType<INetworkProvider>().ToArray());
        services.AddSingleton<IReadOnlyList<IIpLocationProvider>>(sp =>
            sp.GetRequiredService<IReadOnlyList<IDatabaseProvider>>().OfType<IIpLocationProvider>().ToArray());
        services.AddSingleton<IpDatabaseProviderCollection>();
        services.AddHostedService<IpDatabaseWatcher>();
        services.AddHostedService<IpDatabaseUpdater>();
        services.AddSingleton<IpLookupService>();
        services.AddSingleton<DbAvailabilityLogState>();
        return services;
    }
}
