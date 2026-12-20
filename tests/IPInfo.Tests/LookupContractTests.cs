using IPInfo.Models;
using System.Text.Json;
using Xunit;

namespace IPInfo.Tests;

public sealed class LookupContractTests
{
    [Fact]
    public void StandardContract_AlwaysIncludesSixteenFields()
    {
        var result = new IpLookupResponse
        {
            Ip = "fd00::1", IpVersion = 6, IpType = "private", Found = false
        };
        var json = JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web);
        Assert.Equal(16, json.EnumerateObject().Count());
        Assert.Equal("fd00::1", json.GetProperty("ip").GetString());
        Assert.Equal(6, json.GetProperty("ipVersion").GetInt32());
        Assert.Equal("private", json.GetProperty("ipType").GetString());
        Assert.False(json.GetProperty("found").GetBoolean());

        string[] nullable = ["continentCode", "continent", "countryCode", "country", "regionCode", "region",
            "city", "latitude", "longitude", "isp", "asn", "organization"];
        Assert.All(nullable, name => Assert.Equal(JsonValueKind.Null, json.GetProperty(name).ValueKind));
    }

    [Fact]
    public void Details_KeepNumericValuesAndSourceNames()
    {
        var result = new DetailedIpLookupResponse
        {
            Ip = "1.1.1.8", IpVersion = 4, IpType = "public", Found = true,
            Latitude = 0, Longitude = 0, Asn = uint.MaxValue,
            City = "Shanghai", Language = "en",
            FieldLanguages = new Dictionary<string, string> { ["city"] = "en" },
            FieldSources = new Dictionary<string, string> { ["city"] = "ip2region" },
            Sources = [new LookupSource("ip2region", "found") { City = "上海市" }]
        };

        var json = JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web);
        Assert.Equal(20, json.EnumerateObject().Count());
        Assert.Equal(uint.MaxValue, json.GetProperty("asn").GetUInt32());
        Assert.Equal(0, json.GetProperty("latitude").GetDouble());
        Assert.Equal(0, json.GetProperty("longitude").GetDouble());
        Assert.Equal("en", json.GetProperty("language").GetString());
        Assert.Equal("en", json.GetProperty("fieldLanguages").GetProperty("city").GetString());
        Assert.Equal("ip2region", json.GetProperty("fieldSources").GetProperty("city").GetString());
        Assert.Equal("上海市", json.GetProperty("sources")[0].GetProperty("city").GetString());
    }
}
