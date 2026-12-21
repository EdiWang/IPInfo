using IPInfo.Localization;
using IPInfo.Models;
using IPInfo.Networking;
using IPInfo.Resolution;
using System.Net;
using System.Net.Sockets;

namespace IPInfo.Services;

internal sealed class IpLookupService(
    LookupResolver resolver,
    LookupLocalizer localizer,
    DbAvailabilityLogState logState,
    ILogger<IpLookupService> logger)
{
    public LookupResolution Lookup(IPAddress ip, string? provider)
    {
        var resolution = resolver.Resolve(ip, provider);
        if (provider is null && resolution.Sources.Count > 0)
        {
            if (resolution.Status == ResolutionStatus.Success && logState.TryMarkRecovered(ip.AddressFamily))
                logger.LogInformation("Location lookups recovered for {Family}.", ip.AddressFamily);
            else if (resolution.Status == ResolutionStatus.Unavailable && logState.TryMarkUnavailable(ip.AddressFamily))
                logger.LogError("No location database completed the lookup for {Family}.", ip.AddressFamily);
        }
        return resolution;
    }

    public IpLookupResponse Render(IPAddress address, LookupResolution resolution, LanguageChoice language, bool details)
    {
        var display = localizer.Render(resolution, language);
        var ip = address.ToString();
        var version = address.AddressFamily == AddressFamily.InterNetwork ? 4 : 6;
        var type = IpClassifier.Classify(address);
        IpLookupResponse response = details
            ? new DetailedIpLookupResponse
            {
                Ip = ip, IpVersion = version, IpType = type, Found = resolution.Found,
                Language = display.Language,
                FieldLanguages = display.FieldLanguages,
                FieldSources = display.FieldSources,
                Sources = resolution.Sources.Select(Original).ToArray()
            }
            : new IpLookupResponse { Ip = ip, IpVersion = version, IpType = type, Found = resolution.Found };

        return response with
        {
            ContinentCode = display.ContinentCode, Continent = display.Continent,
            CountryCode = display.CountryCode, Country = display.Country,
            RegionCode = display.RegionCode, Region = display.Region, City = display.City,
            Latitude = display.Latitude, Longitude = display.Longitude,
            Isp = display.Isp, Asn = display.Asn, Organization = display.Organization
        };
    }

    private static LookupSource Original(SourceRead read)
    {
        var place = read.Location;
        return new LookupSource(read.Provider, read.Status)
        {
            ContinentCode = place?.ContinentCode, Continent = place?.Continent?.Original,
            CountryCode = place?.CountryCode, Country = place?.Country?.Original,
            RegionCode = place?.RegionCode, Region = place?.Region?.Original, City = place?.City?.Original,
            Latitude = place?.Coordinates?.Latitude, Longitude = place?.Coordinates?.Longitude,
            UnstructuredLocation = place?.UnstructuredLocation,
            Isp = read.Network?.Isp, Asn = read.Network?.Asn, Organization = read.Network?.Organization
        };
    }
}
