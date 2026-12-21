using IPInfo.Configuration;
using IPInfo.Providers;
using IPInfo.Services;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace IPInfo.Tests;

public sealed class ConfigurationTests
{
    private static ServiceProvider Build(params (string Key, string Value)[] settings)
    {
        var config = new ConfigurationManager();
        foreach (var (key, value) in settings)
            config[key] = value;

        return new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(config)
            .AddIpInfoServices()
            .BuildServiceProvider(validateScopes: true);
    }

    private static IpInfoOptions Read(IServiceProvider services) =>
        services.GetRequiredService<IOptions<IpInfoOptions>>().Value;

    [Fact]
    public void Defaults_EnableFourFilesAndThreeProviders()
    {
        using var services = Build();
        var options = Read(services);
        var enabled = services.GetRequiredService<ProviderCatalog>().Enabled;
        Assert.Equal(["dbip-city-lite", "dbip-asn-lite", "ip2region"], enabled.Select(p => p.Id));
        Assert.Equal(4, enabled.Sum(p => p.Files.Count));
        Assert.All(enabled, provider =>
        {
            Assert.True(provider.AutoUpdate);
            Assert.True(provider.Supports(AddressFamily.InterNetwork));
            Assert.True(provider.Supports(AddressFamily.InterNetworkV6));
        });
        var xdb = enabled.Single(p => p.Id == ProviderIds.Ip2Region);
        Assert.Single(xdb.Files, file => file.Supports(AddressFamily.InterNetworkV6));
        Assert.Single(xdb.Files, file => file.Supports(AddressFamily.InterNetwork));
        Assert.False(xdb.Supports(AddressFamily.Unspecified));
        Assert.Equal(Capability.Asn, enabled.Single(p => p.Id == ProviderIds.Asn).Capabilities);
        Assert.Equal(["dbip-city-lite", "ip2region", "qqwry"], options.Resolution.DefaultPriority);
        Assert.Equal(options.Resolution.DefaultPriority, options.Resolution.CountryCodePriority);
        Assert.Equal(["ip2region", "dbip-city-lite", "qqwry"], options.Resolution.CountryOverrides["cn"]);
        Assert.Equal(["ip2region", "qqwry"], options.Resolution.IspPriority);
        Assert.Equal(ResolutionMode.Merge, options.Resolution.Mode);
        Assert.True(options.DatabaseUpdate.Enabled);
        Assert.True(options.DatabaseUpdate.Automatic);
        Assert.Null(options.DatabaseUpdate.MaxAgeDays);
        Assert.Equal("en", options.Localization.DefaultLanguage);
        Assert.True(options.Localization.UseAcceptLanguageHeader);
        Assert.Equal(ProxyMode.Trusted, options.ForwardedHeaders.Mode);
        Assert.Equal(64, options.RateLimiting.IPv6PrefixLength);
        Assert.Equal(10, options.RateLimiting.PerIpPerSecond);
        Assert.Equal(100, options.RateLimiting.GlobalPerSecond);
        Assert.False(options.QueryLogging.Enabled);
        Assert.Equal(["dbip-city-lite", "ip2region"], services.GetRequiredService<IReadOnlyList<ILocationProvider>>().Select(p => p.Id));
    }

    [Fact]
    public void NamedOverrides_ReplacePriorityArraysAndKeepFamilySpecificFiles()
    {
        using var services = Build(
            ("IpDatabases:Providers:DbIpCityLite:Enabled", "false"),
            ("IpDatabases:Providers:DbIpAsnLite:Enabled", "false"),
            ("IpDatabases:Providers:Ip2Region:IPv4Path", "external/v4.xdb"),
            ("IpDatabases:Providers:Ip2Region:IPv6DownloadUrl", "https://example.org/v6.xdb"),
            ("Resolution:DefaultPriority:0", "ip2region"),
            ("Resolution:CountryOverrides:cn:0", "ip2region"),
            ("Resolution:Mode", "Fallback"),
            ("DatabaseUpdate:Automatic", "false"),
            ("DatabaseUpdate:DefaultIntervalHours", "6"),
            ("DatabaseUpdate:MaxConcurrentUpdates", "1"),
            ("Localization:DefaultLanguage", "zh-cn"),
            ("HealthChecks:RequiredProviders:0", "ip2region"),
            ("HealthChecks:RequiredIpVersions:0", "6"),
            ("ForwardedHeaders:KnownNetworks:0", "2001:db8::/32"),
            ("QueryLogging:Enabled", "true"));
        var options = Read(services);
        var xdb = Assert.Single(services.GetRequiredService<ProviderCatalog>().Enabled);
        Assert.Equal("ip2region", xdb.Id);
        Assert.False(xdb.Files[0].IsManaged);
        Assert.Equal("external/v4.xdb", xdb.Files[0].FixedPath);
        Assert.True(xdb.Files[1].IsManaged);
        Assert.Equal("https://example.org/v6.xdb", xdb.Files[1].DownloadUrl);
        Assert.Equal(ResolutionMode.Fallback, options.Resolution.Mode);
        Assert.Equal(["ip2region"], options.Resolution.DefaultPriority);
        Assert.Equal(["ip2region"], options.Resolution.CountryOverrides["CN"]);
        Assert.False(options.DatabaseUpdate.Automatic);
        Assert.Equal(6, options.DatabaseUpdate.DefaultIntervalHours);
        Assert.Equal(1, options.DatabaseUpdate.MaxConcurrentUpdates);
        Assert.Equal("zh-CN", options.Localization.DefaultLanguage);
        Assert.True(options.QueryLogging.Enabled);
    }

    [Theory]
    [InlineData("false")]
    [InlineData("true")]
    public void Startup_RejectsNoLocationProvider(string asn)
    {
        using var services = Build(
            ("IpDatabases:Providers:DbIpCityLite:Enabled", "false"),
            ("IpDatabases:Providers:Ip2Region:Enabled", "false"),
            ("IpDatabases:Providers:DbIpAsnLite:Enabled", asn));
        var ex = Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IStartupValidator>().Validate());
        Assert.Contains("location provider", ex.Message);
    }

    [Theory]
    [InlineData("IpDatabases:Providers:MaxMindGeoLite2City:Enabled", "true")]
    [InlineData("IpDatabases:Providers:Unknown:Enabled", "true")]
    [InlineData("IpDatabases:Providers:0:Type", "Qqwry")]
    [InlineData("IpDatabases:Providers:DbIpCityLite:AutoUpdate", "sometimes")]
    [InlineData("IpDatabases:DataDirectory", " ")]
    [InlineData("IpDatabases:Providers:DbIpCityLite:Path", "")]
    [InlineData("IpDatabases:Providers:Ip2Region:IPv4Path", "/data/dbip-city-lite/managed.mmdb")]
    [InlineData("IpDatabases:Providers:DbIpAsnLite:DownloadUrl", "file:///private.dat")]
    [InlineData("Resolution:DefaultPriority:0", "maxmind-geolite2-city")]
    [InlineData("Resolution:CountryCodePriority:0", "dbip-asn-lite")]
    [InlineData("Resolution:IspPriority:0", "dbip-city-lite")]
    [InlineData("Resolution:Mode", "unknown")]
    [InlineData("HealthChecks:RequiredProviders:0", "qqwry")]
    [InlineData("HealthChecks:RequiredIpVersions:0", "5")]
    [InlineData("ForwardedHeaders:Mode", "123")]
    [InlineData("ForwardedHeaders:KnownNetworks:0", "10.0.0.0/33")]
    [InlineData("ForwardedHeaders:ForwardLimit", "0")]
    [InlineData("ForwardedHeaders:KnownNetworks:0", "127.1/8")]
    [InlineData("ForwardedHeaders:KnownProxies:0", "127.1")]
    [InlineData("ForwardedHeaders:KnownProxies:0", "invalid")]
    [InlineData("RateLimiting:PerIpPerSecond", "0")]
    [InlineData("RateLimiting:GlobalPerSecond", "-1")]
    [InlineData("RateLimiting:IPv6PrefixLength", "129")]
    [InlineData("DatabaseUpdate:Enabled", "wrong")]
    [InlineData("DatabaseUpdate:Automatic", "wrong")]
    [InlineData("DatabaseUpdate:MaxAgeDays", "-1")]
    public void Startup_RejectsInvalidConfiguration(string key, string value)
    {
        using var services = Build((key, value));
        var error = Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<IStartupValidator>().Validate());
        Assert.Contains(key.Split(':')[0], error.Message);
    }

    [Fact]
    public void FixedFileCannotOverlapManagedQqwry()
    {
        using var services = Build(
            ("IpDatabases:DataDirectory", "managed"),
            ("IpDatabases:Providers:Qqwry:Enabled", "true"),
            ("IpDatabases:Providers:DbIpCityLite:Path", "managed/qqwry/operator.dat"));
        Assert.Throws<OptionsValidationException>(() => Read(services));
    }

    [Fact]
    public void AliasedFilePathsAreRejected()
    {
        using var services = Build(
            ("IpDatabases:Providers:DbIpCityLite:Path", "external/example.mmdb"),
            ("IpDatabases:Providers:DbIpAsnLite:Path", "other/../external/example.mmdb"));
        Assert.Throws<OptionsValidationException>(() => Read(services));
    }

    [Fact]
    public void NoncriticalSettingsRecover()
    {
        using var services = Build(
            ("DatabaseUpdate:DefaultIntervalHours", "not-a-number"),
            ("DatabaseUpdate:MaxConcurrentUpdates", "-1"),
            ("Localization:DefaultLanguage", "not-a-language"));
        var options = Read(services);
        Assert.Equal(24, options.DatabaseUpdate.DefaultIntervalHours);
        Assert.Equal(2, options.DatabaseUpdate.MaxConcurrentUpdates);
        Assert.Equal("en", options.Localization.DefaultLanguage);
    }

    [Fact]
    public void MissingQqwryFile_IsSupportedButUnavailable()
    {
        using var services = Build(
            ("IpDatabases:Providers:DbIpCityLite:Enabled", "false"),
            ("IpDatabases:Providers:Ip2Region:Enabled", "false"),
            ("IpDatabases:Providers:DbIpAsnLite:Enabled", "false"),
            ("IpDatabases:Providers:Qqwry:Enabled", "true"),
            ("IpDatabases:Providers:Qqwry:Path", Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.dat")));
        var provider = Assert.Single(services.GetRequiredService<IReadOnlyList<ILocationProvider>>());
        Assert.True(provider.Supports(AddressFamily.InterNetwork));
        Assert.False(provider.IsAvailableFor(AddressFamily.InterNetwork));
        Assert.False(provider.Supports(AddressFamily.InterNetworkV6));
    }

    [Fact]
    public void CombinedProvider_UsesOneInstanceAcrossCapabilities()
    {
        using var file = TestQqwryDatabase.WriteTempFile(
            TestQqwryDatabase.CreateNormalDb("Shanghai", "ISP", padToProviderMinimum: true));
        using var services = Build(
            ("IpDatabases:Providers:Qqwry:Enabled", "true"),
            ("IpDatabases:Providers:Qqwry:Path", file.Path));
        var location = Assert.Single(services.GetRequiredService<IReadOnlyList<ILocationProvider>>(), p => p.Id == ProviderIds.Qqwry);
        var network = Assert.Single(services.GetRequiredService<IReadOnlyList<INetworkProvider>>(), p => p.Id == ProviderIds.Qqwry);
        Assert.Same(location, network);
        var combined = Assert.IsAssignableFrom<ICombinedProvider>(location);
        Assert.Equal("qqwry", combined.Id);
        Assert.True(combined.IsAvailableFor(AddressFamily.InterNetwork));
        Assert.False(combined.IsAvailableFor(AddressFamily.InterNetworkV6));
        var result = combined.LookupBoth(IPAddress.Parse("1.1.1.8"));
        Assert.Equal("Shanghai", result.Location?.UnstructuredLocation);
        Assert.Equal("ISP", result.Network?.Isp);
    }
}
