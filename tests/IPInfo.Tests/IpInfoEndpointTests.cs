using IPInfo.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace IPInfo.Tests;

public sealed class IpInfoEndpointTests
{
    [Fact]
    public async Task EmptyDataDirectory_StartsButCannotServeLocations()
    {
        using var files = new ReaderFixtures();
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("IPINFO_INSTANCE", Guid.NewGuid().ToString("N"))
                .UseSetting("DatabaseUpdate:Enabled", "false")
                .UseSetting("IpDatabases:DataDirectory", files.Root));
        using var client = factory.CreateClient();
        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        using var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    [Fact]
    public async Task DisabledRateLimiter_DoesNotRejectRepeatedQueries()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("Shanghai", "ISP", padToProviderMinimum: true));
        using var factory = CreateFactory(file.Path, perIpPerSecond: 1)
            .WithWebHostBuilder(builder => builder.UseSetting("RateLimiting:Enabled", "false"));
        using var client = factory.CreateClient();
        for (var i = 0; i < 3; i++)
        {
            using var response = await client.GetAsync("/ip/1.1.1.8", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task GetSpecificIp_ReturnsLocation_WhenDatabaseIsAvailable()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("United States", "Google LLC", padToProviderMinimum: true));
        using var factory = CreateFactory(file.Path);
        using var client = factory.CreateClient();

        var result = await client.GetFromJsonAsync<IpLookupResponse>(
            "/ip/1.1.1.8",
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("1.1.1.8", result.Ip);
        Assert.Equal("United States", result.Country);
        Assert.Null(result.Region);
        Assert.Equal("Google LLC", result.Isp);
    }

    [Fact]
    public async Task GetSpecificIp_MergesSourcesIntoASingleLocation()
    {
        using var firstFile = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("United States", "Google LLC", padToProviderMinimum: true));
        using var files = new ReaderFixtures();
        var xdb = files.Write("ipv4.xdb", ReaderFixtures.Xdb(4, "Example|Region|City|Provider 2|US"));
        using var factory = CreateFactory(firstFile.Path).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("IpDatabases:Providers:Ip2Region:Enabled", "true");
            builder.UseSetting("IpDatabases:Providers:Ip2Region:IPv4Path", xdb);
        });
        using var client = factory.CreateClient();

        var result = await client.GetFromJsonAsync<IpLookupResponse>(
            "/ip/1.1.1.8",
            TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("1.1.1.8", result.Ip);
        Assert.Equal("United States", result.Country);
        Assert.Equal("Region", result.Region);
        Assert.Equal("City", result.City);
        Assert.Equal("Provider 2", result.Isp);
    }

    [Fact]
    public async Task GetSelfIp_UsesLeftmostXForwardedForAddress()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("United States", "Google LLC", padToProviderMinimum: true));
        using var factory = CreateFactory(file.Path);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "1.1.1.8, 10.0.0.1");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var result = await response.Content.ReadFromJsonAsync<IpLookupResponse>(
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(result);
        Assert.Equal("1.1.1.8", result.Ip);
        Assert.Equal(4, result.IpVersion);
    }

    [Fact]
    public async Task GetSelfIp_ReturnsEmptyLocationForDocumentationAddress()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("United States", "Google LLC", padToProviderMinimum: true));
        using var factory = CreateFactory(file.Path);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "2001:db8::8");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var result = await response.Content.ReadFromJsonAsync<IpLookupResponse>(
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(result);
        Assert.Equal("2001:db8::8", result.Ip);
        Assert.Equal("documentation", result.IpType);
        Assert.False(result.Found);
        Assert.Null(result.Country);
        Assert.Null(result.Region);
        Assert.Null(result.Isp);
    }

    [Fact]
    public async Task GetSpecificIp_ReturnsBadRequest_WhenIpIsInvalid()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("United States", "Google LLC", padToProviderMinimum: true));
        using var factory = CreateFactory(file.Path);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            "/ip/999.999.999.999",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Request_ReturnsServiceUnavailable_WhenDatabaseIsMissing()
    {
        var missingPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid():N}.dat");
        using var factory = CreateFactory(missingPath);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(
            "/ip/1.1.1.8",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task DbInfo_ReturnsPublicMetadataWithoutFullPath_WhenDatabaseIsAvailable()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("United States", "Google LLC", padToProviderMinimum: true));
        using var factory = CreateFactory(file.Path);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            "/db-info",
            TestContext.Current.CancellationToken);
        using var document = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken),
            cancellationToken: TestContext.Current.CancellationToken);

        var root = document.RootElement;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var database = root.GetProperty("databases").EnumerateArray().Single();
        Assert.Equal("Healthy", root.GetProperty("status").GetString());
        Assert.Equal("qqwry", database.GetProperty("provider").GetString());
        Assert.Equal("dat", database.GetProperty("type").GetString());
        Assert.False(database.GetProperty("automatic").GetBoolean());
        Assert.True(database.GetProperty("sizeBytes").GetInt64() > 0);
        Assert.DoesNotContain(Path.GetFileName(file.Path), root.GetRawText());
        Assert.True(database.GetProperty("available").GetBoolean());
        Assert.False(root.TryGetProperty("path", out _));
    }

    [Fact]
    public async Task DbInfo_ReturnsUnhealthyMetadata_WhenDatabaseIsMissing()
    {
        var missingPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid():N}.dat");
        using var factory = CreateFactory(missingPath);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(
            "/db-info",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("Unhealthy", report.GetProperty("status").GetString());
        Assert.False(report.GetProperty("databases")[0].GetProperty("available").GetBoolean());
    }

    [Fact]
    public async Task HealthChecks_ReturnHealthy_WhenDatabaseIsAvailable()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("United States", "Google LLC", padToProviderMinimum: true));
        using var factory = CreateFactory(file.Path);
        using var client = factory.CreateClient();

        using var live = await client.GetAsync(
            "/health/live",
            TestContext.Current.CancellationToken);
        using var ready = await client.GetAsync(
            "/health/ready",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
    }

    [Fact]
    public async Task HealthChecks_KeepLivenessSeparateFromDatabaseReadiness()
    {
        var missingPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"{Guid.NewGuid():N}.dat");
        using var factory = CreateFactory(missingPath);
        using var client = factory.CreateClient();

        using var live = await client.GetAsync(
            "/health/live",
            TestContext.Current.CancellationToken);
        using var ready = await client.GetAsync(
            "/health/ready",
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    [Fact]
    public async Task RateLimiting_UsesLeftmostXForwardedForAddressAsPartitionKey()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("United States", "Google LLC", padToProviderMinimum: true));
        using var factory = CreateFactory(file.Path, perIpPerSecond: 1);
        using var client = factory.CreateClient();

        var first = await SendLookupWithXForwardedFor(client, "1.1.1.8, 10.0.0.1");
        var secondSameClient = await SendLookupWithXForwardedFor(client, "::ffff:1.1.1.8, 10.0.0.2");
        var thirdDifferentClient = await SendLookupWithXForwardedFor(client, "1.1.1.9, 10.0.0.1");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, secondSameClient.StatusCode);
        Assert.True(secondSameClient.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal("application/problem+json", secondSameClient.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, thirdDifferentClient.StatusCode);
    }

    [Fact]
    public async Task IPv6OnlyFile_ServesCallerAndExplicitQueriesAndSkipsSpecialAddresses()
    {
        using var files = new ReaderFixtures();
        var xdb = files.Write("6.xdb", ReaderFixtures.Xdb(6, "Japan|0|Tokyo|ISP|JP"));
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.UseSetting("IPINFO_INSTANCE", Guid.NewGuid().ToString("N"))
                .UseSetting("DatabaseUpdate:Enabled", "false")
                .UseSetting("IpDatabases:DataDirectory", files.Root)
                .UseSetting("ForwardedHeaders:Mode", "TrustAll")
                .UseSetting("IpDatabases:Providers:Ip2Region:IPv6Path", xdb));
        using var client = factory.CreateClient();
        var token = TestContext.Current.CancellationToken;
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "2606:4700:4700::1111");
        foreach (var path in new[] { "/", "/ip", "/ip/2606:4700:4700:0:0:0:0:1111" })
        {
            var result = await client.GetFromJsonAsync<IpLookupResponse>(path, token);
            Assert.NotNull(result);
            Assert.Equal("2606:4700:4700::1111", result.Ip);
            Assert.Equal(6, result.IpVersion);
            Assert.Equal("Tokyo", result.City);
        }

        var special = await client.GetFromJsonAsync<IpLookupResponse>("/ip/fe80::1", token);
        Assert.NotNull(special);
        Assert.Null(special.City);
        using var unavailable = await client.GetAsync("/ip/8.8.8.8", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
    }

    [Theory]
    [InlineData("::1", 200)]
    [InlineData("::ffff:10.0.0.2", 200)]
    [InlineData("2001:db8::1", 200)]
    [InlineData("127.1", 400)]
    [InlineData("1.1.1.8", 503)]
    [InlineData("2606:4700:4700::1111", 422)]
    public async Task MissingQqwry_DistinguishesSpecialInvalidUnavailableAndUnsupported(string ip, int status)
    {
        using var files = new ReaderFixtures();
        using var factory = CreateFactory(Path.Combine(files.Root, "absent.dat"));
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/ip/" + ip, TestContext.Current.CancellationToken);
        Assert.Equal(status, (int)response.StatusCode);
        if (status != 200) Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task DefaultTrust_IgnoresClaimAndNormalizesExplicitTarget()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("Test", "ISP", padToProviderMinimum: true));
        using var factory = CreateFactory(file.Path).WithWebHostBuilder(builder =>
            builder.UseSetting("ForwardedHeaders:Mode", "Trusted"));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "8.8.8.8");
        var result = await client.GetFromJsonAsync<IpLookupResponse>("/ip/::ffff:1.1.1.8",
            TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal("1.1.1.8", result.Ip);
        Assert.Equal("ISP", result.Isp);
        Assert.False(result.Found);
        using var self = await client.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateFactory(string dbPath, int perIpPerSecond = 1000)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ForwardedHeaders:Mode", "TrustAll");
                builder.UseSetting("IpDatabases:Providers:DbIpCityLite:Enabled", "false");
                builder.UseSetting("IpDatabases:Providers:DbIpAsnLite:Enabled", "false");
                builder.UseSetting("IpDatabases:Providers:Ip2Region:Enabled", "false");
                builder.UseSetting("IpDatabases:Providers:Qqwry:Enabled", "true");
                builder.UseSetting("IpDatabases:Providers:Qqwry:Path", dbPath);
                builder.UseSetting("IPINFO_INSTANCE", Guid.NewGuid().ToString("N"))
                    .UseSetting("DatabaseUpdate:Enabled", "false");
                builder.UseSetting("RateLimiting:PerIpPerSecond", perIpPerSecond.ToString());
                builder.UseSetting("RateLimiting:GlobalPerSecond", "1000");
            });
    }

    private static Task<HttpResponseMessage> SendLookupWithXForwardedFor(HttpClient client, string xForwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/ip/1.1.1.8");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", xForwardedFor);
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
