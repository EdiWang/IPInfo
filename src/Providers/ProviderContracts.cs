using IPInfo.Services;
using System.Net;
using System.Net.Sockets;

namespace IPInfo.Providers;

internal interface IDatabaseProvider
{
    string Id { get; }
    bool Supports(AddressFamily family);
    bool IsAvailableFor(AddressFamily family);
    IReadOnlyList<DbFileInfo> GetFileInfos();
}

internal interface ILocationProvider : IDatabaseProvider
{
    LocationRecord? LookupLocation(IPAddress address);
}

internal interface INetworkProvider : IDatabaseProvider
{
    NetworkRecord? LookupNetwork(IPAddress address);
}

// DAT and XDB supply location and ISP in the same read.
internal interface ICombinedProvider : ILocationProvider, INetworkProvider
{
    ProviderRecord LookupBoth(IPAddress address);

    LocationRecord? ILocationProvider.LookupLocation(IPAddress address) => LookupBoth(address).Location;
    NetworkRecord? INetworkProvider.LookupNetwork(IPAddress address) => LookupBoth(address).Network;
}

internal sealed record ProviderRecord(LocationRecord? Location, NetworkRecord? Network);
internal sealed record NetworkRecord(string? Isp = null, uint? Asn = null, string? Organization = null);
internal sealed record Coordinates(double Latitude, double Longitude);
internal sealed record PlaceName(string Original, IReadOnlyDictionary<string, string>? Translations = null);

internal sealed record LocationRecord
{
    public string? ContinentCode { get; init; }
    public PlaceName? Continent { get; init; }
    public string? CountryCode { get; init; }
    public PlaceName? Country { get; init; }
    public string? RegionCode { get; init; }
    public PlaceName? Region { get; init; }
    public PlaceName? City { get; init; }
    public Coordinates? Coordinates { get; init; }
    public string? UnstructuredLocation { get; init; }
}
