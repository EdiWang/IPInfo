using IPInfo.Models;
using IPInfo.Providers;
using System.Net;

namespace IPInfo.Services;

internal sealed class IpLookupService(
    IpDatabaseProviderCollection databases,
    DbAvailabilityLogState logState,
    ILogger<IpLookupService> logger)
{
    public bool Supports(IPAddress ip) => databases.Locations.Any(provider => provider.Supports(ip.AddressFamily));

    public bool IsAvailable(IPAddress ip)
    {
        if (databases.HasAvailableLocation(ip.AddressFamily))
        {
            logState.MarkAvailable();
            return true;
        }

        if (logState.TryMarkUnavailable())
            logger.LogError("No location database is available for {Family}.", ip.AddressFamily);
        return false;
    }

    public IpLocationResult Lookup(IPAddress ip, ClientIpResolution? clientIp = null)
    {
        var locations = LookupAll(ip);
        return new IpLocationResult
        {
            QueryIp = ip.ToString(),
            ClientIpV4 = clientIp?.IpV4?.ToString(),
            ClientIpV6 = clientIp?.IpV6?.ToString(),
            Country = locations.Select(location => location?.Location?.UnstructuredLocation ?? location?.Location?.Country?.Original ?? string.Empty).ToArray(),
            Area = locations.Select(location => string.Join(" ", new[]
            {
                location?.Location?.Region?.Original, location?.Location?.City?.Original
            }.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct())).ToArray(),
            Isp = locations.Select(location => location?.Network?.Isp ?? string.Empty).ToArray()
        };
    }

    public static IpLocationResult CreateEmptyResult(ProviderCatalog catalog, IPAddress ip, ClientIpResolution? clientIp)
    {
        var count = catalog.Enabled.Count(p => p.Capabilities.HasFlag(Capability.Location));
        string[] CreateEmptyValues() => Enumerable.Repeat(string.Empty, count).ToArray();

        return new IpLocationResult
        {
            QueryIp = ip.ToString(),
            ClientIpV4 = clientIp?.IpV4?.ToString(),
            ClientIpV6 = clientIp?.IpV6?.ToString(),
            Country = CreateEmptyValues(),
            Area = CreateEmptyValues(),
            Isp = CreateEmptyValues()
        };
    }

    private ProviderRecord?[] LookupAll(IPAddress ip)
    {
        var results = new ProviderRecord?[databases.Locations.Count];
        for (var i = 0; i < databases.Locations.Count; i++)
        {
            var provider = databases.Locations[i];
            if (!provider.IsAvailableFor(ip.AddressFamily))
            {
                continue;
            }

            try
            {
                results[i] = provider is ICombinedProvider combined
                    ? combined.LookupBoth(ip)
                    : new ProviderRecord(provider.LookupLocation(ip), null);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Configured IP database provider at index {Index} failed to resolve {Ip}.", i, ip);
            }
        }

        return results;
    }
}
