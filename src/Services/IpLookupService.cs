using IPInfo.Models;
using IPInfo.Providers;
using IPInfo.Resolution;
using System.Net;

namespace IPInfo.Services;

internal sealed class IpLookupService(
    LookupResolver resolver,
    IReadOnlyList<ILocationProvider> providers,
    DbAvailabilityLogState logState,
    ILogger<IpLookupService> logger)
{
    public LookupResolution Lookup(IPAddress ip)
    {
        var resolution = resolver.ResolvePublic(ip);
        if (resolution.Status == ResolutionStatus.Success)
            logState.MarkAvailable();
        else if (resolution.Status == ResolutionStatus.Unavailable && logState.TryMarkUnavailable())
            logger.LogError("No location database completed the lookup for {Family}.", ip.AddressFamily);

        return resolution;
    }

    // Preserve the per-provider arrays until the 3.0 HTTP contract is enabled.
    public IpLocationResult ToLegacyResult(LookupResolution resolution, IPAddress ip, ClientIpResolution? clientIp)
    {
        var locations = providers.Select(p => resolution.Sources.First(r => r.Provider == p.Id)).ToArray();
        return new IpLocationResult
        {
            QueryIp = ip.ToString(),
            ClientIpV4 = clientIp?.IpV4?.ToString(),
            ClientIpV6 = clientIp?.IpV6?.ToString(),
            Country = locations.Select(r => r.Location?.UnstructuredLocation ?? r.Location?.Country?.Original ?? string.Empty).ToArray(),
            Area = locations.Select(r => string.Join(" ", new[]
            {
                r.Location?.Region?.Original, r.Location?.City?.Original
            }.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct())).ToArray(),
            Isp = locations.Select(r => r.Network?.Isp ?? string.Empty).ToArray()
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
}
