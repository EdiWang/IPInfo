using IPInfo.Configuration;
using IPInfo.Providers;
using IPInfo.Resolution;
using IPInfo.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;
using Xunit;
using static IPInfo.Providers.ProviderIds;

namespace IPInfo.Tests;

public sealed class ResolutionTests
{
    private static readonly IPAddress Target = IPAddress.Parse("8.8.8.8");
    private static readonly Coordinates Point = new(0, 120.123456789);
    private readonly Geo _city = new(City);
    private readonly Geo _xdb = new(Ip2Region);
    private readonly Geo _qq = new(Qqwry);
    private readonly Holder _asn = new();
    private readonly ConfigurationManager _config = new();

    private LookupResolver Create()
    {
        using var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(_config)
            .AddIpInfoConfiguration().BuildServiceProvider();
        var options = services.GetRequiredService<IOptions<IpInfoOptions>>().Value;
        // Deliberately unrelated to geographic, country or ISP priority.
        return new LookupResolver([_qq, _asn, _xdb, _city], Options.Create(options), NullLogger<LookupResolver>.Instance);
    }

    private static LocationRecord Place(string? country, string? region = null, string? city = null,
        Coordinates? point = null) => new()
    {
        CountryCode = country,
        Region = region is null ? null : new(region),
        City = city is null ? null : new(city),
        Coordinates = point
    };

    [Theory]
    [InlineData("en")]
    [InlineData("zh-CN")]
    public void ChinaConflict_PreservesPrimaryAndOriginalRecords(string language)
    {
        _config["Localization:DefaultLanguage"] = language;
        _city.Value = Place("CN", "Shandong", "Jinan", Point) with
        {
            ContinentCode = "AS", Continent = new("Asia"), Country = new("China")
        };
        _xdb.Value = Place("CN", "江苏省", "南京市") with { Country = new("中国") };
        _xdb.Isp = "Carrier";
        _qq.Isp = "Other";
        var result = Create().Resolve(Target);
        Assert.True(result.Found);
        Assert.Equal("南京市", result.Location?.City?.Original);
        Assert.Equal("江苏省", result.Location?.Region?.Original);
        Assert.Equal("中国", result.Location?.Country?.Original);
        Assert.Null(result.Location?.Coordinates);
        Assert.Equal(new NetworkRecord("Carrier", uint.MaxValue, "Owner"), result.Network);
        Assert.Equal("Jinan", result.Sources.Single(r => r.Provider == City).Location?.City?.Original);
        Assert.Equal(Point, _city.Value.Coordinates);
        Assert.Equal(9, result.FieldSources.Count);
        foreach (var key in new[] { "countryCode", "continentCode", "continent" })
            Assert.Equal(City, result.FieldSources[key]);
        foreach (var key in new[] { "country", "region", "city", "isp" })
            Assert.Equal(Ip2Region, result.FieldSources[key]);
        Assert.Equal(Asn, result.FieldSources["asn"]);
        Assert.Equal(Asn, result.FieldSources["organization"]);
        Assert.All(new[] { _qq, _city, _xdb }, p => Assert.Equal(1, p.Calls));
        Assert.Equal(1, _asn.Calls);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("浙江省", null)]
    [InlineData("浙江", "杭州市")]
    public void CompatibleHierarchy_ImportsOnlyMissingFieldsAndOneCoordinatePair(string? region, string? city)
    {
        _xdb.Value = Place("CN", region, city);
        _city.Value = Place("CN", "Zhejiang", "Hangzhou", Point) with { RegionCode = "CN-ZJ" };
        var result = Create().Resolve(Target);
        Assert.Equal(region ?? "Zhejiang", result.Location?.Region?.Original);
        Assert.Equal(city ?? "Hangzhou", result.Location?.City?.Original);
        Assert.Equal(Point, result.Location?.Coordinates);
        Assert.Equal(City, result.FieldSources["regionCode"]);
        Assert.Equal(city is null ? City : Ip2Region, result.FieldSources["city"]);
        Assert.Equal(City, result.FieldSources["latitude"]);
        Assert.Equal(City, result.FieldSources["longitude"]);
    }

    [Theory]
    [InlineData("Jiangsu", null)]
    [InlineData("Hangzhou", null)]
    [InlineData("浙江省", "CN-JS")]
    public void AmbiguousOrConflictingRegion_BlocksCityAndCoordinates(string region, string? code)
    {
        _xdb.Value = Place("CN", region) with { RegionCode = code };
        _city.Value = Place("CN", "Zhejiang", "Hangzhou", Point) with { RegionCode = "CN-ZJ" };
        var result = Create().Resolve(Target);
        Assert.Null(result.Location?.City);
        Assert.Null(result.Location?.Coordinates);
        Assert.DoesNotContain("latitude", result.FieldSources.Keys);
    }

    [Fact]
    public void NewCity_DropsCoarserCoordinatePair()
    {
        _city.Value = Place("US", "California", point: Point);
        _xdb.Value = Place("US", "California", "Oakland");
        var result = Create().Resolve(Target);
        Assert.Equal("Oakland", result.Location?.City?.Original);
        Assert.Null(result.Location?.Coordinates);
        Assert.DoesNotContain("latitude", result.FieldSources.Keys);
        Assert.DoesNotContain("longitude", result.FieldSources.Keys);
    }

    [Fact]
    public void SameRegionDifferentCity_BlocksCoordinates()
    {
        _xdb.Value = Place("CN", "浙江省", "宁波市");
        _city.Value = Place("CN", "Zhejiang", "Hangzhou", Point);
        var result = Create().Resolve(Target);
        Assert.Equal("宁波市", result.Location?.City?.Original);
        Assert.Null(result.Location?.Coordinates);
    }

    [Fact]
    public void CountryPriority_ExcludesInconsistentRecordsEvenWhenGeographicPriorityDisagrees()
    {
        _city.Value = Place("TW", "Taipei", point: Point);
        _xdb.Value = Place("CN", "浙江省", "杭州市");
        _config["Resolution:CountryOverrides:TW:0"] = Ip2Region;
        _config["Resolution:CountryOverrides:TW:1"] = City;
        var result = Create().Resolve(Target);
        Assert.Equal("TW", result.Location?.CountryCode);
        Assert.Equal("Taipei", result.Location?.Region?.Original);
        Assert.Null(result.Location?.City);
        _config["Resolution:CountryCodePriority:0"] = Ip2Region;
        result = Create().Resolve(Target);
        Assert.Equal("CN", result.Location?.CountryCode);
        Assert.Equal("杭州市", result.Location?.City?.Original);
        Assert.Null(result.Location?.Coordinates);
    }

    [Theory]
    [InlineData("US", "DefaultPriority")]
    [InlineData("CN", "CountryOverrides:CN")]
    public void Fallback_UsesConfiguredSingleRecordButIndependentNetwork(string country, string setting)
    {
        _config["Resolution:Mode"] = "Fallback";
        var first = country == "US" ? _xdb : _city;
        var second = country == "US" ? _city : _xdb;
        _config[$"Resolution:{setting}:0"] = first.Id;
        _config[$"Resolution:{setting}:1"] = second.Id;
        _config["Resolution:IspPriority:0"] = Qqwry;
        first.Value = Place(country);
        second.Value = Place(country, "Region", "City", Point);
        _qq.Isp = "Raw ISP";
        _xdb.Isp = "Carrier";
        var result = Create().Resolve(Target);
        Assert.Equal(first.Value, result.Location);
        Assert.Equal(first.Id, result.FieldSources["countryCode"]);
        Assert.Equal(new NetworkRecord("Raw ISP", uint.MaxValue, "Owner"), result.Network);
    }

    [Fact]
    public void ExplicitAsn_SkipsAllGeographicProviders()
    {
        var result = Create().Resolve(Target, Asn);
        Assert.Equal(ResolutionStatus.Success, result.Status);
        Assert.False(result.Found);
        Assert.Equal("found", Assert.Single(result.Sources).Status);
        Assert.Equal(new NetworkRecord(null, uint.MaxValue, "Owner"), result.Network);
        Assert.Equal(0, _city.Calls + _xdb.Calls + _qq.Calls);
    }

    [Fact]
    public void ExplicitLocation_SuppressesSupplementaryReadsAndOverridesPriorities()
    {
        _config["Resolution:IspPriority:0"] = Qqwry;
        _xdb.Value = Place("CN");
        _xdb.Isp = "Carrier";
        _city.Value = Place("CN", "Zhejiang");
        var result = Create().Resolve(Target, Ip2Region);
        Assert.Equal(_xdb.Value, result.Location);
        Assert.Equal(new NetworkRecord("Carrier"), result.Network);
        Assert.Equal(0, _city.Calls + _asn.Calls + _qq.Calls);
        Assert.Single(result.Sources);
    }

    [Fact]
    public void SpecialAddress_ValidatesProviderAndSkipsEveryReader()
    {
        var resolver = Create();
        Assert.Equal(ResolutionStatus.InvalidProvider, resolver.Resolve(IPAddress.Loopback, "disabled").Status);
        Assert.Empty(resolver.Resolve(IPAddress.Loopback).Sources);
        Assert.Equal(0, _city.Calls + _xdb.Calls + _qq.Calls + _asn.Calls);
    }

    [Fact]
    public void GeographicMissIsSuccess_ButNetworkAloneCannotMaskTotalFailure()
    {
        _qq.Supported = false;
        _city.Fail = true;
        var resolver = Create();
        var result = resolver.Resolve(Target);
        Assert.Equal(ResolutionStatus.Success, result.Status);
        Assert.False(result.Found);
        Assert.Equal(["unsupported", "found", "notFound", "error"], result.Sources.Select(r => r.Status));
        _xdb.Available = false;
        result = resolver.Resolve(Target);
        Assert.Equal(ResolutionStatus.Unavailable, result.Status);
        Assert.Equal("unavailable", result.Sources.Single(r => r.Provider == Ip2Region).Status);
        Assert.Equal(ResolutionStatus.Unsupported, resolver.Resolve(Target, Qqwry).Status);
        Assert.Equal(ResolutionStatus.Unavailable, resolver.Resolve(Target, City).Status);
        Assert.Equal(ResolutionStatus.Unavailable, resolver.Resolve(Target, Ip2Region).Status);
        _city.Supported = _xdb.Supported = false;
        Assert.Equal(ResolutionStatus.Unsupported, resolver.Resolve(Target).Status);
    }

    [Fact]
    public void IspOnlyAndUnstructuredText_DoNotInventGeography()
    {
        _qq.Value = new LocationRecord { UnstructuredLocation = "Unknown campus" };
        _qq.Isp = "Raw ISP";
        var result = Create().Resolve(Target, Qqwry);
        Assert.False(result.Found);
        Assert.Equal("Raw ISP", result.Network.Isp);
        Assert.Equal("Unknown campus", Assert.Single(result.Sources).Location?.UnstructuredLocation);
        _qq.Value = new LocationRecord { UnstructuredLocation = "美国" };
        Assert.Equal("US", Create().Resolve(Target, Qqwry).Location?.CountryCode);
    }

    [Theory]
    [InlineData("8.8.8.8", "杭州市", true)]
    [InlineData("2606:4700:4700::1111", "南京市", false)]
    public void RegisteredReaders_MergeActualBinaryFixtures(string ip, string expectedCity, bool compatible)
    {
        using var files = new ReaderFixtures();
        const string path = "IpDatabases:Providers:";
        _config["IpDatabases:DataDirectory"] = files.Root;
        _config[path + "DbIpCityLite:Path"] = files.Write("city.mmdb", ReaderFixtures.City());
        _config[path + "DbIpAsnLite:Path"] = files.Write("asn.mmdb", ReaderFixtures.Asn());
        _config[path + "Ip2Region:IPv4Path"] = files.Write("4.xdb", ReaderFixtures.Xdb(4, "中国|浙江省|杭州市|ISP|CN"));
        _config[path + "Ip2Region:IPv6Path"] = files.Write("6.xdb", ReaderFixtures.Xdb(6, "中国|江苏省|南京市|0|CN"));
        using var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(_config)
            .AddIpInfoServices().BuildServiceProvider();
        var resolver = services.GetRequiredService<LookupResolver>();
        var target = IPAddress.Parse(ip);
        var result = resolver.Resolve(target);
        Assert.Equal(expectedCity, result.Location?.City?.Original);
        Assert.Equal(compatible ? new Coordinates(0, -90) : null, result.Location?.Coordinates);
        Assert.Equal(new NetworkRecord(compatible ? "ISP" : null, uint.MaxValue, "Test ISP"), result.Network);
        Assert.Equal(3, result.Sources.Count);
        Assert.Equal(ResolutionStatus.InvalidProvider, resolver.Resolve(target, Qqwry).Status);
        var cityOnly = resolver.Resolve(target, City);
        Assert.Equal("Hangzhou", cityOnly.Location?.City?.Original);
        Assert.Equal(new NetworkRecord(), cityOnly.Network);
        Assert.Single(cityOnly.Sources);
    }

    [Fact]
    public void MatchingRegionCodesAndNativeNames_AllowCoordinateCompletion()
    {
        _city.Value = Place("JP", "Tokyo", "Chiyoda", Point) with
        {
            RegionCode = "JP-13", City = new("Chiyoda", new Dictionary<string, string> { ["ja"] = "千代田区" })
        };
        _xdb.Value = Place("JP", "東京都", "千代田区") with { RegionCode = "JP-13" };
        _config["Resolution:CountryOverrides:JP:0"] = Ip2Region;
        _config["Resolution:CountryOverrides:JP:1"] = City;
        var result = Create().Resolve(Target);
        Assert.Equal("千代田区", result.Location?.City?.Original);
        Assert.Equal(Point, result.Location?.Coordinates);
        Assert.Equal(City, result.FieldSources["latitude"]);
    }

    [Fact]
    public void InvalidCoordinatesAndFailedAuxiliaryRead_DoNotDiscardLocation()
    {
        _city.Value = Place("US", point: new Coordinates(10, double.NaN));
        _asn.Fail = true;
        var result = Create().Resolve(Target);
        Assert.True(result.Found);
        Assert.Equal(ResolutionStatus.Success, result.Status);
        Assert.Null(result.Location?.Coordinates);
        Assert.Equal(new NetworkRecord(), result.Network);
        Assert.Equal("error", result.Sources.Single(r => r.Provider == Asn).Status);
        Assert.Equal(ResolutionStatus.Unavailable, Create().Resolve(Target, Asn).Status);
    }

    [Theory]
    [InlineData("Merge")]
    [InlineData("Fallback")]
    public void UnavailableFirstChoice_UsesNextGeographyAndIndependentIsp(string mode)
    {
        _config["Resolution:Mode"] = mode;
        _city.Value = Place("CN", "Zhejiang", "Hangzhou", Point);
        _xdb.Available = false;
        _qq.Isp = "Secondary";
        var result = Create().Resolve(Target);
        Assert.Equal(_city.Value, result.Location);
        Assert.Equal("Secondary", result.Network.Isp);
        Assert.Equal(Qqwry, result.FieldSources["isp"]);
        Assert.Equal(0, _xdb.Calls);
        Assert.Equal("unavailable", result.Sources.Single(r => r.Provider == Ip2Region).Status);
    }

    [Fact]
    public void CountryOnly_CannotImportCityWithoutRegionOrGuessACountry()
    {
        _city.Value = Place("CN", city: "Hangzhou", point: Point);
        _xdb.Value = Place("CN");
        var result = Create().Resolve(Target);
        Assert.Equal(_xdb.Value, result.Location);

        _city.Value = Place(null, "Zhejiang", "Hangzhou", Point);
        result = Create().Resolve(Target);
        Assert.Equal(_xdb.Value, result.Location);
    }

    [Fact]
    public void ExplicitMiss_DoesNotUseAvailableFallbackOrAsn()
    {
        _city.Value = Place("US", "California");
        var result = Create().Resolve(Target, Ip2Region);
        Assert.Equal(ResolutionStatus.Success, result.Status);
        Assert.False(result.Found);
        Assert.Equal("notFound", Assert.Single(result.Sources).Status);
        Assert.Empty(result.FieldSources);
        Assert.Equal(0, _city.Calls + _asn.Calls + _qq.Calls);
    }

    private abstract class Stub(string id) : IDatabaseProvider
    {
        public string Id => id;
        public bool Supported { get; set; } = true;
        public bool Available { get; set; } = true;
        public int Calls { get; protected set; }
        public bool Supports(AddressFamily family) => Supported;
        public bool IsAvailableFor(AddressFamily family) => Available;
        public IReadOnlyList<DbFileInfo> GetFileInfos() => [];
    }

    private sealed class Geo(string id) : Stub(id), ICombinedProvider
    {
        public bool Fail { get; set; }
        public LocationRecord? Value { get; set; }
        public string? Isp { get; set; }

        public ProviderRecord LookupBoth(IPAddress address)
        {
            Calls++;
            if (Fail) throw new InvalidDataException("Private file path");
            return new(Value, Isp is null ? null : new NetworkRecord(Isp));
        }
    }

    private sealed class Holder() : Stub(Asn), INetworkProvider
    {
        public bool Fail { get; set; }
        public NetworkRecord? LookupNetwork(IPAddress address)
        {
            Calls++;
            if (Fail) throw new InvalidDataException();
            return new(Asn: uint.MaxValue, Organization: "Owner");
        }
    }
}
