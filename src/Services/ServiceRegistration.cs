using IPInfo.Configuration;
using IPInfo.DatabaseManagement;
using IPInfo.Localization;
using IPInfo.Providers;
using IPInfo.Resolution;

namespace IPInfo.Services;

internal static class ServiceRegistration
{
    public static IServiceCollection AddIpInfoServices(this IServiceCollection services)
    {
        services.AddIpInfoConfiguration();
        services.AddSingleton<IpDatabaseProviderCollection>();
        services.AddSingleton(sp => sp.GetRequiredService<IpDatabaseProviderCollection>().All);
        services.AddSingleton(sp => sp.GetRequiredService<IpDatabaseProviderCollection>().Locations);
        services.AddSingleton<IReadOnlyList<INetworkProvider>>(sp =>
            sp.GetRequiredService<IpDatabaseProviderCollection>().All.OfType<INetworkProvider>().ToArray());
        services.AddHostedService<IpDatabaseWatcher>();
        services.AddSingleton(TimeProvider.System);
        services.AddHttpClient(DatabaseDownloader.ClientName, client =>
        {
            client.Timeout = Timeout.InfiniteTimeSpan;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("IPInfo/3.0");
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(30),
            MaxAutomaticRedirections = 5
        });
        services.AddSingleton<DatabaseDownloader>();
        services.AddSingleton<DatabaseUpdates>();
        services.AddHostedService<IpDatabaseUpdater>();
        services.AddSingleton<LookupResolver>();
        services.AddSingleton<LanguageNegotiator>();
        services.AddSingleton<LookupLocalizer>();
        services.AddSingleton<IpLookupService>();
        services.AddSingleton<DbAvailabilityLogState>();
        return services;
    }
}
