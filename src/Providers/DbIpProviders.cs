using IPInfo.Services;
using MaxMind.GeoIP2;
using System.Net;
using System.Net.Sockets;

namespace IPInfo.Providers;

internal abstract class DbIpProvider : IDatabaseProvider, IDisposable
{
    protected readonly LocalDatabase<DatabaseReader> Database;
    public string Id { get; }

    protected DbIpProvider(ProviderDefinition definition, ILogger logger, DatabaseStorage storage)
    {
        Id = definition.Id;
        Database = storage.Open(Id, definition.Files.Single(), ".mmdb", path => Open(path, Id), logger);
    }

    public bool Supports(AddressFamily family) =>
        family is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6;

    public bool IsAvailableFor(AddressFamily family) => Supports(family) && Database.IsAvailable;
    public IReadOnlyList<DbFileInfo> GetFileInfos() => [Database.Info];
    public void Dispose() => Database.Dispose();

    internal static DatabaseReader Open(string path, string id)
    {
        var reader = new DatabaseReader(path, MaxMind.Db.FileAccessMode.MemoryMapped);
        try
        {
            var metadata = reader.Metadata;
            var expectedType = id switch
            {
                ProviderIds.City => metadata.DatabaseType == "DBIP-City-Lite",
                ProviderIds.Asn => metadata.DatabaseType == "DBIP-ASN-Lite (compat=GeoLite2-ASN)",
                _ => false
            };
            if (!expectedType || metadata.IPVersion != 6 || metadata.BinaryFormatMajorVersion != 2)
                throw new InvalidDataException("Unexpected DB-IP database type, address family or version.");

            // Exercise the tree and decoder. A lookup miss is a valid result.
            foreach (var probe in new[] { IPAddress.Parse("8.8.8.8"), IPAddress.Parse("2001:4860:4860::8888") })
            {
                if (id == ProviderIds.City) reader.TryCity(probe, out _);
                else reader.TryAsn(probe, out _);
            }
            return reader;
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }
}

internal sealed class DbIpCityProvider(ProviderDefinition definition, ILogger logger, DatabaseStorage storage)
    : DbIpProvider(definition, logger, storage), ILocationProvider
{
    public LocationRecord? LookupLocation(IPAddress address) => Database.Read(reader =>
    {
        if (!reader.TryCity(address, out var result)) return null;

        var region = result.Subdivisions.FirstOrDefault();
        var position = result.Location;
        return new LocationRecord
        {
            ContinentCode = result.Continent.Code,
            Continent = Name(result.Continent.Names),
            CountryCode = result.Country.IsoCode,
            Country = Name(result.Country.Names),
            Region = region is null ? null : Name(region.Names),
            City = Name(result.City.Names),
            Coordinates = position.Latitude is double lat and >= -90 and <= 90 &&
                          position.Longitude is double lon and >= -180 and <= 180
                ? new Coordinates(lat, lon) : null
        };
    });

    private static PlaceName? Name(IReadOnlyDictionary<string, string> names)
    {
        var name = names.GetValueOrDefault("en");
        if (string.IsNullOrWhiteSpace(name))
            name = names.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Value).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        return name is null ? null : new PlaceName(name.Trim(), names);
    }
}

internal sealed class DbIpAsnProvider(ProviderDefinition definition, ILogger logger, DatabaseStorage storage)
    : DbIpProvider(definition, logger, storage), INetworkProvider
{
    public NetworkRecord? LookupNetwork(IPAddress address) => Database.Read(reader =>
    {
        if (!reader.TryAsn(address, out var result)) return null;

        var organization = result.AutonomousSystemOrganization?.Trim();
        var number = result.AutonomousSystemNumber;
        if (number is < 0 or > uint.MaxValue)
            throw new InvalidDataException("Invalid ASN value.");
        return number is null && string.IsNullOrEmpty(organization)
            ? null
            : new NetworkRecord(Asn: (uint?)number,
                Organization: string.IsNullOrEmpty(organization) ? null : organization);
    });
}
