using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;
using System.Text.Json;
using Xunit;

namespace IPInfo.Tests;

public sealed class LookupEndpointTests : IDisposable
{
    private static readonly string[] Fields =
    [
        "ip", "ipVersion", "ipType", "found", "continentCode", "continent", "countryCode", "country",
        "regionCode", "region", "city", "latitude", "longitude", "isp", "asn", "organization"
    ];
    private static readonly string[] Details = ["language", "fieldLanguages", "fieldSources", "sources"];
    private readonly ReaderFixtures _files = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private WebApplicationFactory<Program> Factory(bool populated = true, bool negotiate = true) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("IPINFO_INSTANCE", Guid.NewGuid().ToString("N"))
                .UseSetting("DatabaseUpdate:Enabled", "false")
                .UseSetting("IpDatabases:DataDirectory", _files.Root)
                .UseSetting("ForwardedHeaders:Mode", "TrustAll")
                .UseSetting("Localization:UseAcceptLanguageHeader", negotiate.ToString());
            if (!populated) return;
            const string prefix = "IpDatabases:Providers:";
            builder.UseSetting(prefix + "DbIpCityLite:Path", _files.Write("city.mmdb", ReaderFixtures.City()))
                .UseSetting(prefix + "DbIpAsnLite:Path", _files.Write("asn.mmdb", ReaderFixtures.Asn()))
                .UseSetting(prefix + "Ip2Region:IPv4Path", _files.Write("4.xdb",
                    ReaderFixtures.Xdb(4, "中国|浙江省|杭州市|Carrier|CN")));
            // Leave IPv6 XDB missing to exercise partial availability.
        });

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        return JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync(Token));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/ip")]
    [InlineData("/ip/::ffff:8.8.8.8")]
    public async Task Standard_AlwaysUsesTheSameSixteenFields(string path)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "::ffff:8.8.8.8");
        using var response = await client.GetAsync(path, Token);
        var result = await Json(response);
        Assert.Equal(Fields.Order(), result.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("8.8.8.8", result.GetProperty("ip").GetString());
        Assert.Equal(4, result.GetProperty("ipVersion").GetInt32());
        Assert.Equal("public", result.GetProperty("ipType").GetString());
        Assert.True(result.GetProperty("found").GetBoolean());
        Assert.Equal("Hangzhou", result.GetProperty("city").GetString());
        Assert.Equal("CN-ZJ", result.GetProperty("regionCode").GetString());
        Assert.Equal(0, result.GetProperty("latitude").GetDouble());
        Assert.Equal(-90, result.GetProperty("longitude").GetDouble());
        Assert.Equal("Carrier", result.GetProperty("isp").GetString());
        Assert.Equal(uint.MaxValue, result.GetProperty("asn").GetUInt32());
        Assert.Equal("Test ISP", result.GetProperty("organization").GetString());
        Assert.Equal("en", Assert.Single(response.Content.Headers.ContentLanguage));
        Assert.Contains("Accept-Language", response.Headers.Vary);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/ip")]
    [InlineData("/ip/8.8.8.8")]
    public async Task Details_RestrictSourcesAndKeepOriginalNames(string path)
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "8.8.8.8");
        client.DefaultRequestHeaders.Add("Accept-Language", "zh-CN");
        using var response = await client.GetAsync(path + "?details=true&lang=en-US&provider=ip2region", Token);
        var result = await Json(response);
        Assert.Equal(Fields.Concat(Details).Order(), result.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("en", Assert.Single(response.Content.Headers.ContentLanguage));
        Assert.DoesNotContain("Accept-Language", response.Headers.Vary);
        Assert.Equal("en", result.GetProperty("language").GetString());
        Assert.Equal("Hangzhou", result.GetProperty("city").GetString());
        Assert.Equal("en", result.GetProperty("fieldLanguages").GetProperty("city").GetString());
        Assert.Equal("ip2region", result.GetProperty("fieldSources").GetProperty("city").GetString());
        var source = Assert.Single(result.GetProperty("sources").EnumerateArray());
        Assert.Equal("found", source.GetProperty("status").GetString());
        Assert.Equal("ip2region", source.GetProperty("provider").GetString());
        Assert.Equal("杭州市", source.GetProperty("city").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("asn").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("latitude").ValueKind);
    }

    [Theory]
    [InlineData("", true, "zh-CN", "杭州市")]
    [InlineData("?lang=zh-Hans", false, "zh-CN", "杭州市")]
    [InlineData("?details=false", false, "en", "Hangzhou")]
    [InlineData("?lang=original", true, null, "杭州市")]
    public async Task LanguageHeaders_FollowNegotiation(string query, bool enabled, string? tag, string city)
    {
        using var factory = Factory(negotiate: enabled);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Accept-Language", "en;q=0.4, zh-CN;q=0.9");
        using var response = await client.GetAsync("/ip/8.8.8.8" + query, Token);
        var result = await Json(response);
        Assert.Equal(tag, response.Content.Headers.ContentLanguage.SingleOrDefault());
        Assert.Equal(enabled && query == "", response.Headers.Vary.Contains("Accept-Language"));
        Assert.Equal(city, result.GetProperty("city").GetString());
        Assert.Equal(16, result.EnumerateObject().Count());
    }

    [Fact]
    public async Task ExplicitAsn_WorksWithoutAnyAvailableLocationFile()
    {
        using var factory = Factory(false).WithWebHostBuilder(builder =>
            builder.UseSetting("IpDatabases:Providers:DbIpAsnLite:Path", _files.Write("only.mmdb", ReaderFixtures.Asn())));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/ip/1.1.1.1?provider=dbip-asn-lite&details=true", Token);
        var result = await Json(response);
        Assert.False(result.GetProperty("found").GetBoolean());
        Assert.Equal(uint.MaxValue, result.GetProperty("asn").GetUInt32());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("country").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("isp").ValueKind);
        Assert.Equal("found", Assert.Single(result.GetProperty("sources").EnumerateArray()).GetProperty("status").GetString());
        using var ordinary = await client.GetAsync("/ip/1.1.1.1", Token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ordinary.StatusCode);
    }

    [Fact]
    public async Task PartialAvailability_IsReportedWithoutInternalPaths()
    {
        using var factory = Factory();
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/ip/2606:4700:4700::1111?details=true", Token);
        var result = await Json(response);
        Assert.True(result.GetProperty("found").GetBoolean());
        Assert.Equal(6, result.GetProperty("ipVersion").GetInt32());
        var rows = result.GetProperty("sources").EnumerateArray();
        Assert.Equal("unavailable", rows.Single(r => r.GetProperty("provider").GetString() == "ip2region")
            .GetProperty("status").GetString());
        Assert.DoesNotContain("mmdb", result.ToString());
        Assert.DoesNotContain("xdb", result.ToString());
        using var unavailable = await client.GetAsync("/ip/2606:4700:4700::1111?provider=ip2region", Token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
    }

    [Theory]
    [InlineData("::ffff:8.8.8.8", "8.8.8.8")]
    [InlineData("2606:4700:4700:0:0:0:0:1111", "2606:4700:4700::1111")]
    public async Task Plain_ReturnsOnlyNormalizedCallerWithoutFiles(string caller, string expected)
    {
        using var factory = Factory(false);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", caller);
        using var response = await client.GetAsync("/ip/plain", Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(expected, await response.Content.ReadAsStringAsync(Token));
    }

    [Theory]
    [InlineData("lang=fr")]
    [InlineData("lang=")]
    [InlineData("lang=en&lang=zh")]
    [InlineData("provider=qqwry")]
    [InlineData("provider=unknown")]
    [InlineData("provider=")]
    [InlineData("provider=ip2region&provider=dbip-city-lite")]
    [InlineData("details=")]
    [InlineData("details=1")]
    [InlineData("details=true&details=false")]
    public async Task InvalidOptions_PrecedeSpecialAddressHandling(string query)
    {
        using var factory = Factory(false);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/ip/::1?" + query, Token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));
        Assert.Equal(400, problem.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task SpecialAddress_DetailsHaveNoSourcesEvenWhenProviderSelected()
    {
        using var factory = Factory(false);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/ip/::1?provider=ip2region&details=true&lang=original", Token);
        var result = await Json(response);
        Assert.False(result.GetProperty("found").GetBoolean());
        Assert.Equal("loopback", result.GetProperty("ipType").GetString());
        Assert.All(Fields.Skip(4), field => Assert.Equal(JsonValueKind.Null, result.GetProperty(field).ValueKind));
        Assert.Empty(result.GetProperty("sources").EnumerateArray());
        Assert.Empty(result.GetProperty("fieldSources").EnumerateObject());
        Assert.Empty(result.GetProperty("fieldLanguages").EnumerateObject());
        Assert.Equal("original", result.GetProperty("language").GetString());
        Assert.Empty(response.Content.Headers.ContentLanguage);
    }

    [Fact]
    public async Task HealthyMissAndMissingFiles_ReturnNotFoundAndUnavailableSources()
    {
        using var factory = Factory(false).WithWebHostBuilder(builder =>
            builder.UseSetting("IpDatabases:Providers:DbIpCityLite:Path",
                _files.Write("miss.mmdb", ReaderFixtures.City(hit: false))));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/ip/1.1.1.1?details=true", Token);
        var result = await Json(response);
        Assert.False(result.GetProperty("found").GetBoolean());
        Assert.All(Fields.Skip(4), field => Assert.Equal(JsonValueKind.Null, result.GetProperty(field).ValueKind));
        var rows = result.GetProperty("sources").EnumerateArray().ToDictionary(
            row => row.GetProperty("provider").GetString()!, row => row.GetProperty("status").GetString());
        Assert.Equal("notFound", rows["dbip-city-lite"]);
        Assert.Equal("unavailable", rows["dbip-asn-lite"]);
        Assert.Equal("unavailable", rows["ip2region"]);
    }

    [Fact]
    public async Task UnstructuredQqwryText_OnlyAppearsInOriginalSource()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("Unknown campus", "Carrier", padToProviderMinimum: true));
        using var factory = Factory(false).WithWebHostBuilder(builder =>
            builder.UseSetting("IpDatabases:Providers:Qqwry:Enabled", "true")
                .UseSetting("IpDatabases:Providers:Qqwry:Path", file.Path));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/ip/1.1.1.8?provider=qqwry&details=true", Token);
        var result = await Json(response);
        Assert.False(result.GetProperty("found").GetBoolean());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("country").ValueKind);
        Assert.Equal("Carrier", result.GetProperty("isp").GetString());
        Assert.Equal("Unknown campus", result.GetProperty("sources")[0].GetProperty("unstructuredLocation").GetString());
        Assert.DoesNotContain(file.Path, result.ToString());
    }

    [Theory]
    [InlineData("GET", "/ip/plain", 400)]
    [InlineData("POST", "/ip", 405)]
    [InlineData("GET", "/ip/1.1.1.1/city", 404)]
    public async Task RoutingAndCallerErrors_ReturnProblemDetails(string method, string path, int status)
    {
        using var factory = Factory(false);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await client.SendAsync(request, Token);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task OpenApi_IsAvailableOfflineAndMatchesLookupFields()
    {
        using var factory = Factory(false);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v3.json", Token);
        var doc = await Json(response);
        var paths = doc.GetProperty("paths");
        foreach (var path in new[] { "/", "/ip", "/ip/{ip}", "/ip/plain", "/db-info", "/health/live", "/health/ready", "/openapi/v3.json" })
            Assert.True(paths.GetProperty(path).TryGetProperty("get", out _));
        var definitions = doc.GetProperty("components").GetProperty("schemas");
        Assert.Equal(Fields.Order(), Keys("Lookup"));
        Assert.Equal(Fields.Concat(Details).Order(), Keys("DetailedLookup"));
        IEnumerable<string> Keys(string name) => definitions.GetProperty(name).GetProperty("required")
            .EnumerateArray().Select(v => v.GetString()!).Order();
    }
}
