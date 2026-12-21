using IPInfo.Configuration;
using IPInfo.Localization;
using IPInfo.Providers;
using IPInfo.Resolution;
using IPInfo.Services;
using Microsoft.Extensions.Options;
using System.Net;
using Xunit;

namespace IPInfo.Tests;

public sealed class LocalizationTests
{
    private static readonly LookupLocalizer Localizer = new([]);
    private static LanguageNegotiator Negotiator(string fallback = "en", bool enabled = true)
    {
        var options = new IpInfoOptions();
        options.Localization.DefaultLanguage = fallback;
        options.Localization.UseAcceptLanguageHeader = enabled;
        return new(Options.Create(options));
    }

    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("ZH-Hans", "zh-CN")]
    [InlineData("zh-cn", "zh-CN")]
    [InlineData("ORIGINAL", "original")]
    public void ExplicitLanguageWins(string input, string expected)
    {
        var choice = Negotiator().Select(input, "de, en");
        Assert.NotNull(choice);
        Assert.Equal(expected, choice.Language);
        Assert.False(choice.VaryByAcceptLanguage);
        Assert.Equal(expected == "original" ? null : expected, choice.ContentLanguage);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("en_US")]
    [InlineData("en-")]
    [InlineData("zh-Hant")]
    [InlineData("fr")]
    [InlineData("en,zh")]
    [InlineData("*")]
    public void RejectsInvalidOrUnsupportedExplicitOption(string value) =>
        Assert.Null(Negotiator().Select(value, "en"));

    [Theory]
    [InlineData("de, en-US;q=0.7, zh-Hans;q=0.9", "zh-CN")]
    [InlineData("zh;q=0.7, en-GB;q=0.9", "en")]
    [InlineData("fr, zh-CN;q=0.5, en;q=0.5", "zh-CN")]
    [InlineData("en;q=0, *;q=1", "zh-CN")]
    [InlineData("zh-CN;q=0, en", "en")]
    [InlineData("zh-CN;q=0, zh;q=1, en;q=0.5", "en")]
    [InlineData("zh;q=1, zh-CN;q=0.2, en;q=0.5", "en")]
    [InlineData("en-US;q=0, en;q=1, *;q=0.8", "zh-CN")]
    [InlineData("*;q=1, zh-CN;q=0", "en")]
    [InlineData("original, zh-Hans", "zh-CN")]
    [InlineData("original, fr", "en")]
    [InlineData("zh;q=invalid", "en")]
    [InlineData(null, "en")]
    public void NegotiatesSupportedRanges(string? header, string expected) =>
        Assert.Equal(new LanguageChoice(expected, true), Negotiator().Select(null, header));

    [Fact]
    public void HeaderCanBeDisabledAndInvalidDefaultUsesEnglish()
    {
        Assert.Equal(new LanguageChoice("zh-CN", false), Negotiator("zh-CN", false).Select(null, "en"));
        Assert.Equal(new LanguageChoice("en", true), Negotiator("fr").Select(null, "de"));
    }

    private static LookupResolution Selected(LocationRecord place)
    {
        var network = new NetworkRecord("原始 ISP", 15169, "Original Org");
        var sources = new Dictionary<string, string>
        {
            ["countryCode"] = ProviderIds.City, ["region"] = ProviderIds.Ip2Region,
            ["city"] = ProviderIds.Ip2Region
        };
        return new(ResolutionStatus.Success, [new SourceRead(ProviderIds.Ip2Region, "found", place, network)],
            place, network, sources);
    }

    [Theory]
    [InlineData("江苏", "南京", "CN-JS", "Jiangsu", "Nanjing", "江苏省", "南京市")]
    [InlineData("Inner Mongolia", "Hohhot", "CN-NM", "Inner Mongolia", "Hohhot", "内蒙古自治区", "呼和浩特市")]
    [InlineData("浙江省", "Taizhou", "CN-ZJ", "Zhejiang", "Taizhou", "浙江省", "台州市")]
    [InlineData("Jiangsu", "Taizhou", "CN-JS", "Jiangsu", "Taizhou", "江苏省", "泰州市")]
    [InlineData("Anhui", "Suzhou", "CN-AH", "Anhui", "Suzhou", "安徽省", "宿州市")]
    [InlineData("Jiangsu", "Suzhou", "CN-JS", "Jiangsu", "Suzhou", "江苏省", "苏州市")]
    [InlineData("Shaanxi", "Xian", "CN-SN", "Shaanxi", "Xi'an", "陕西省", "西安市")]
    [InlineData("Shanghai", "浦东新区", "CN-SH", "Shanghai", "Shanghai", "上海市", "上海市")]
    [InlineData("北京", null, "CN-BJ", "Beijing", "Beijing", "北京市", "北京市")]
    [InlineData("重庆市", null, "CN-CQ", "Chongqing", "Chongqing", "重庆市", "重庆市")]
    [InlineData("天津市", null, "CN-TJ", "Tianjin", "Tianjin", "天津市", "天津市")]
    public void NamesAreScopedAndRenderingPreservesIdentity(string region, string? city, string code,
        string enRegion, string enCity, string zhRegion, string zhCity)
    {
        var raw = new LocationRecord
        {
            ContinentCode = "AS", CountryCode = "CN", Region = new(region),
            City = city is null ? null : new(city), Coordinates = new(0, 120.1234567)
        };
        var value = Selected(raw);
        var en = Localizer.Render(value, new("en", false));
        var zh = Localizer.Render(value, new("zh-CN", false));
        var original = Localizer.Render(value, new("original", false));
        Assert.Equal(("Asia", "China", enRegion, enCity), (en.Continent, en.Country, en.Region, en.City));
        Assert.Equal(("亚洲", "中国", zhRegion, zhCity), (zh.Continent, zh.Country, zh.Region, zh.City));
        Assert.Equal((region, city), (original.Region, original.City));
        Assert.Null(original.Country);
        Assert.Equal("zh-CN", zh.FieldLanguages["city"]);
        Assert.Equal("en", en.FieldLanguages["region"]);
        foreach (var result in new[] { en, zh, original })
        {
            Assert.Equal(code, result.RegionCode);
            Assert.Equal(ProviderIds.Ip2Region, result.FieldSources["regionCode"]);
            Assert.Equal(0, result.Latitude);
            Assert.Equal(120.1234567, result.Longitude);
            Assert.Equal("原始 ISP", result.Isp);
            Assert.Equal("Original Org", result.Organization);
            Assert.Equal(15169u, result.Asn);
        }
        Assert.Same(raw, Assert.Single(value.Sources).Location);
        Assert.DoesNotContain("regionCode", value.FieldSources.Keys);
    }

    [Fact]
    public void FallsBackPerFieldWithoutGuessingLanguages()
    {
        var location = new LocationRecord
        {
            CountryCode = "JP", RegionCode = "JP-01",
            Region = new("北海道", new Dictionary<string, string> { ["en"] = "Hokkaido" }),
            City = new("Sapporo", new Dictionary<string, string> { ["zh-Hans"] = "札幌市" })
        };
        var result = Localizer.Render(Selected(location), new("zh-CN", true));
        Assert.Equal("JP-01", result.RegionCode);
        Assert.Equal("Hokkaido", result.Region);
        Assert.Equal("en", result.FieldLanguages["region"]);
        Assert.Equal("札幌市", result.City);
        Assert.Equal("zh-CN", result.FieldLanguages["city"]);
        var unknown = Localizer.Render(Selected(location with { City = new("Unknown label") }), new("zh-CN", false));
        Assert.Equal("Unknown label", unknown.City);
        Assert.Equal("unknown", unknown.FieldLanguages["city"]);
        Assert.Null(unknown.Continent);
        Assert.DoesNotContain("continent", unknown.FieldLanguages.Keys);
    }

    [Fact]
    public void UnknownHierarchyNeverBorrowsAnotherRegionsTranslation()
    {
        var place = new LocationRecord { CountryCode = "CN", Region = new("Unknown"), City = new("Taizhou") };
        var result = Localizer.Render(Selected(place), new("zh-CN", false));
        Assert.Null(result.RegionCode);
        Assert.Equal("Taizhou", result.City);
        Assert.Null(PlaceIndex.City("CN-ZJ", "南京市"));
        Assert.Null(PlaceIndex.City("CN-SH", "浦东新区"));
        Assert.Null(PlaceIndex.Region("US", "Shanghai"));
    }

    [Fact]
    public void OriginalUsesEachWinningSourceWithoutChangingLabelsOrAttribution()
    {
        var original = new LocationRecord
        {
            CountryCode = "CN", Country = new("China"),
            Region = new("广东省"), City = new("Guangzhou", new Dictionary<string, string>
            {
                ["en"] = "Guangzhou", ["zh-CN"] = "广州市"
            })
        };
        var value = Selected(original);
        var raw = Localizer.Render(value, new("original", false));
        Assert.Equal(("China", "广东省", "Guangzhou"), (raw.Country, raw.Region, raw.City));
        Assert.Equal("en", raw.FieldLanguages["country"]);
        Assert.Equal("zh-CN", raw.FieldLanguages["region"]);
        Assert.Equal("en", raw.FieldLanguages["city"]);
        Assert.Equal("CN-GD", raw.RegionCode);
        Assert.Equal(ProviderIds.Ip2Region, raw.FieldSources["city"]);
        Assert.Same(original, value.Location);
    }

    [Fact]
    public void ExtraCatalogCanSupplyMissingTranslationsWithoutRunningInOriginalMode()
    {
        var catalog = new ExtraCatalog();
        var localizer = new LookupLocalizer([catalog]);
        var value = Selected(new LocationRecord { CountryCode = "FR", City = new("Paris") });
        Assert.Equal("Paris", localizer.Render(value, new("original", false)).City);
        Assert.Equal(0, catalog.Calls);
        Assert.Equal("巴黎", localizer.Render(value, new("zh-CN", false)).City);
        Assert.Equal(1, catalog.Calls);
    }

    private sealed class ExtraCatalog : IAdditionalPlaceNames
    {
        public int Calls { get; private set; }
        public string? Find(LocationRecord location, string field, string language)
        {
            Calls++;
            return (location.CountryCode, location.City?.Original, field, language) == ("FR", "Paris", "city", "zh-CN")
                ? "巴黎" : null;
        }
    }

    [Fact]
    public void EmbeddedCatalog_AllCanonicalNamesAndAliasesRoundTrip()
    {
        using var stream = typeof(LookupLocalizer).Assembly.GetManifestResourceStream("IPInfo.Localization.Data.places.tsv");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var totals = new Dictionary<string, int>();
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            var expected = new Place(fields[0], fields[1], fields[2], fields[3]);
            totals[expected.Kind] = totals.GetValueOrDefault(expected.Kind) + 1;
            foreach (var name in fields.Skip(2))
            {
                Assert.False(string.IsNullOrWhiteSpace(name));
                var match = expected.Kind switch
                {
                    "continent" => PlaceIndex.Continent(expected.Code),
                    "country" => PlaceIndex.CountryByName(name),
                    "city" => PlaceIndex.City(expected.Code, name),
                    _ => PlaceIndex.Region("CN", name)
                };
                Assert.Equal(expected, match);
            }
            if (expected.Kind == "country") Assert.Equal(expected, PlaceIndex.Country(expected.Code));
            if (expected.Kind == "city") Assert.NotNull(PlaceIndex.Region("CN", expected.Code));
        }
        Assert.Equal(7, totals["continent"]);
        Assert.Equal(249, totals["country"]);
        Assert.Equal(30, totals["region"]);
        Assert.Equal(4, totals["municipality"]);
        Assert.Equal(333, totals["city"]);
    }

    [Fact]
    public void RegisteredServices_RenderOnlyTheSelectedRecordAcrossLanguages()
    {
        using var files = new ReaderFixtures();
        var config = new ConfigurationManager();
        config["IpDatabases:DataDirectory"] = files.Root;
        config["IpDatabases:Providers:DbIpCityLite:Path"] = files.Write("city.mmdb", ReaderFixtures.City());
        config["IpDatabases:Providers:Ip2Region:IPv4Path"] = files.Write("4.xdb",
            ReaderFixtures.Xdb(4, "中国|江苏省|南京市|ISP|CN"));
        using var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(config)
            .AddIpInfoServices().BuildServiceProvider();
        var resolver = services.GetRequiredService<LookupResolver>();
        var localizer = services.GetRequiredService<LookupLocalizer>();
        var language = services.GetRequiredService<LanguageNegotiator>();
        var target = IPAddress.Parse("8.8.8.8");
        var resolved = resolver.Resolve(target);
        var en = localizer.Render(resolved, language.Select(null, "en")!);
        var zh = localizer.Render(resolved, language.Select(null, "zh")!);
        Assert.Equal("Nanjing", en.City);
        Assert.Equal("南京市", zh.City);
        Assert.Equal(en.FieldSources, zh.FieldSources);
        Assert.Null(en.Latitude);
        Assert.Null(zh.Longitude);
        var single = resolver.Resolve(target, ProviderIds.Ip2Region);
        Assert.Single(single.Sources);
        Assert.Equal("Nanjing", localizer.Render(single, new("en", false)).City);
    }
}
