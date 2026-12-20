using IPInfo.Models;
using IPInfo.Providers;
using System.Net;

namespace IPInfo.Services;

internal sealed class IpLookupService(
    IpDatabaseProviderCollection databases,
    ILogger<IpLookupService> logger)
{
    public IpLocationResult Lookup(IPAddress ip, ClientIpResolution? clientIp = null)
    {
        var locations = LookupAll(ip);
        return new IpLocationResult
        {
            QueryIp = ip.ToString(),
            ClientIpV4 = clientIp?.IpV4?.ToString(),
            ClientIpV6 = clientIp?.IpV6?.ToString(),
            Country = locations.Select(location => location?.Location?.UnstructuredLocation ?? string.Empty).ToArray(),
            Area = CreateEmptyValues(),
            Isp = locations.Select(location => location?.Network?.Isp ?? string.Empty).ToArray()
        };
    }

    public IpLocationResult CreateEmptyResult(string queryIp, ClientIpResolution? clientIp = null)
    {
        return new IpLocationResult
        {
            QueryIp = queryIp,
            ClientIpV4 = clientIp?.IpV4?.ToString(),
            ClientIpV6 = clientIp?.IpV6?.ToString(),
            Country = CreateEmptyValues(),
            Area = CreateEmptyValues(),
            Isp = CreateEmptyValues()
        };
    }

    private ProviderRecord?[] LookupAll(IPAddress ip)
    {
        var results = new ProviderRecord?[databases.Count];
        for (var i = 0; i < databases.Providers.Count; i++)
        {
            var provider = databases.Providers[i];
            if (!provider.IsAvailableFor(ip.AddressFamily))
            {
                continue;
            }

            try
            {
                results[i] = provider.LookupBoth(ip);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Configured IP database provider at index {Index} failed to resolve {Ip}.", i, ip);
            }
        }

        return results;
    }

    private string[] CreateEmptyValues()
    {
        return Enumerable.Repeat(string.Empty, databases.Count).ToArray();
    }
}
