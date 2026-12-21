using IPInfo.Configuration;
using IPInfo.DatabaseManagement;
using System.Security.Cryptography;
using IPInfo.Providers;
using IPInfo.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace IPInfo.Tests;

public sealed class ReaderTests : IDisposable
{
    private readonly ReaderFixtures _files = new();
    private readonly DatabaseOptions _options = new();
    private static readonly IPAddress V4 = IPAddress.Parse("8.8.8.8");
    private static readonly IPAddress V6 = IPAddress.Parse("2001:4860:4860::8888");

    public ReaderTests() => _options.DataDirectory = _files.Root;
    public void Dispose() => _files.Dispose();

    private IpDatabaseProviderCollection Open() => new(new ProviderCatalog(_options), NullLoggerFactory.Instance);

    private void WriteDefaults()
    {
        var providers = _options.Providers;
        providers.DbIpCityLite.Path = _files.Write("city.mmdb", ReaderFixtures.City());
        providers.DbIpAsnLite.Path = _files.Write("asn.mmdb", ReaderFixtures.Asn());
        providers.Ip2Region.IPv4Path = _files.Write("4.xdb", ReaderFixtures.Xdb(4, "中国|浙江省|杭州市|阿里|CN"));
        providers.Ip2Region.IPv6Path = _files.Write("6.xdb", ReaderFixtures.Xdb(6, "United States|CA|Mountain View|0|US"));
    }

    [Fact]
    public void DefaultReaders_ReturnIndependentLocationAndNetworkRecords()
    {
        WriteDefaults();
        using var set = Open();
        Assert.True(set.AreAllAvailable);
        Assert.Equal(4, set.GetFileInfos().Count);
        Assert.Equal(2, set.Locations.Count);
        var city = set.All.OfType<DbIpCityProvider>().Single();
        var asn = set.All.OfType<DbIpAsnProvider>().Single();
        var xdb = set.All.OfType<ICombinedProvider>().Single();

        foreach (var ip in new[] { V4, V6 })
        {
            var location = city.LookupLocation(ip);
            Assert.NotNull(location);
            Assert.Equal("AS", location.ContinentCode);
            Assert.Equal("CN", location.CountryCode);
            Assert.Equal("China", location.Country?.Original);
            Assert.Equal("中国", location.Country?.Translations?["zh-CN"]);
            Assert.Equal("Zhejiang", location.Region?.Original);
            Assert.Equal("Hangzhou", location.City?.Original);
            Assert.Equal(new Coordinates(0, -90), location.Coordinates);
            Assert.Equal(new NetworkRecord(Asn: uint.MaxValue, Organization: "Test ISP"), asn.LookupNetwork(ip));
        }
        Assert.Equal("杭州市", xdb.LookupLocation(V4)?.City?.Original);
        Assert.Equal("阿里", xdb.LookupNetwork(V4)?.Isp);
        Assert.Equal("Mountain View", xdb.LookupLocation(V6)?.City?.Original);
        Assert.Null(xdb.LookupNetwork(V6));
    }

    [Fact]
    public void MmdbMiss_DoesNotMarkFileUnavailable()
    {
        _options.Providers.DbIpCityLite.Path = _files.Write("miss.mmdb", ReaderFixtures.City(hit: false));
        _options.Providers.DbIpAsnLite.Path = _files.Write("asn.mmdb", ReaderFixtures.Asn(hit: false));
        using var set = Open();
        Assert.True(set.HasAnyAvailable);
        Assert.Null(set.All.OfType<DbIpCityProvider>().Single().LookupLocation(V4));
        Assert.Null(set.All.OfType<DbIpAsnProvider>().Single().LookupNetwork(V6));
    }

    [Theory]
    [InlineData(91, 0)]
    [InlineData(0, -181)]
    [InlineData(double.NaN, 10)]
    public void InvalidCoordinate_DropsPairOnly(double latitude, double longitude)
    {
        _options.Providers.DbIpCityLite.Path = _files.Write("city.mmdb",
            ReaderFixtures.City(latitude: latitude, longitude: longitude));
        using var set = Open();
        var record = set.All.OfType<DbIpCityProvider>().Single().LookupLocation(V4);
        Assert.NotNull(record);
        Assert.Null(record.Coordinates);
        Assert.Equal("CN", record.CountryCode);
    }

    [Fact]
    public void SwappedProducts_AreRejectedAndReleaseTheirFiles()
    {
        WriteDefaults();
        var providers = _options.Providers;
        (providers.DbIpCityLite.Path, providers.DbIpAsnLite.Path) =
            (providers.DbIpAsnLite.Path, providers.DbIpCityLite.Path);
        (providers.Ip2Region.IPv4Path, providers.Ip2Region.IPv6Path) =
            (providers.Ip2Region.IPv6Path, providers.Ip2Region.IPv4Path);
        using var set = Open();
        Assert.False(set.HasAnyAvailable);
        foreach (var info in set.GetFileInfos())
        {
            Assert.False(info.IsAvailable);
            using var exclusive = File.Open(info.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }

    [Theory]
    [InlineData("GeoLite2-City", 6)]
    [InlineData("DBIP-City-Lite", 4)]
    [InlineData("DBIP-City", 6)]
    public void UnsupportedMmdb_DoesNotEnableGeographicLookup(string product, int version)
    {
        _options.Providers.DbIpCityLite.Path = _files.Write("bad.mmdb", ReaderFixtures.City(product, version));
        _options.Providers.DbIpAsnLite.Path = _files.Write("valid.mmdb", ReaderFixtures.Asn());
        using var set = Open();
        Assert.False(set.HasAnyAvailable);
        Assert.True(set.All.Single(p => p.Id == ProviderIds.Asn).IsAvailableFor(V4.AddressFamily));
    }

    [Fact]
    public void UnsupportedAsnMetadata_IsRejected()
    {
        _options.Providers.DbIpAsnLite.Path = _files.Write("bad.mmdb", ReaderFixtures.Asn("DBIP-ASN-Lite"));
        using var set = Open();
        Assert.False(set.All.Single(p => p.Id == ProviderIds.Asn).IsAvailableFor(V6.AddressFamily));
    }

    [Fact]
    public void TruncatedMmdb_DoesNotDisableOtherProviders()
    {
        WriteDefaults();
        File.WriteAllBytes(_options.Providers.DbIpCityLite.Path!, ReaderFixtures.City()[..100]);
        using var set = Open();
        Assert.False(set.AreAllAvailable);
        Assert.True(set.HasAnyAvailable);
        Assert.Single(set.GetFileInfos(), f => !f.IsAvailable);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("truncated")]
    [InlineData("version")]
    [InlineData("vector")]
    [InlineData("empty")]
    [InlineData("pointer")]
    [InlineData("emptyPointerBeforeData")]
    [InlineData("emptyPointerAfterData")]
    [InlineData("fields")]
    public void BadIPv4File_DoesNotDisableIPv6(string defect)
    {
        var bytes = ReaderFixtures.Xdb(4, defect == "fields" ? "invalid" : "US|CA|City|0|US");
        switch (defect)
        {
            case "truncated": bytes = bytes[..^1]; break;
            case "version": bytes[0] = 2; break;
            case "vector": bytes[256]++; break;
            case "empty": Array.Clear(bytes, 256, 65536 * 8); break;
            case "pointer": bytes[^1] = 255; break;
            case "emptyPointerBeforeData":
            case "emptyPointerAfterData":
                bytes[^6] = 0;
                bytes[^5] = 0;
                BitConverter.GetBytes(defect == "emptyPointerBeforeData" ? 0 : BitConverter.ToInt32(bytes, 8) + 1)
                    .CopyTo(bytes, bytes.Length - 4);
                break;
        }
        if (defect != "missing")
            _options.Providers.Ip2Region.IPv4Path = _files.Write("4.xdb", bytes);
        _options.Providers.Ip2Region.IPv6Path = _files.Write("6.xdb", ReaderFixtures.Xdb(6, "Japan|0|Tokyo|0|JP"));
        using var set = Open();
        var provider = set.All.OfType<ICombinedProvider>().Single();
        Assert.True(provider.Supports(V4.AddressFamily));
        Assert.False(provider.IsAvailableFor(V4.AddressFamily));
        Assert.True(provider.IsAvailableFor(V6.AddressFamily));
        Assert.Equal("Tokyo", provider.LookupLocation(V6)?.City?.Original);
        Assert.Throws<InvalidOperationException>(() => provider.LookupBoth(V4));
    }

    [Theory]
    [InlineData(4, "1.1.1.1", "200.0.0.1")]
    [InlineData(6, "::1", "9000::1")]
    public void XdbWithEmptyPayloads_RemainsReadable(int family, string emptyAddress, string namedAddress)
    {
        var addressFamily = family == 4 ? AddressFamily.InterNetwork : AddressFamily.InterNetworkV6;
        var emptyPath = _files.Write("empty.xdb", ReaderFixtures.Xdb(family, ""));
        using (var empty = Ip2RegionProvider.OpenSearcher(emptyPath, addressFamily))
        {
            Assert.Null(Ip2RegionProvider.Parse(empty.Search(emptyAddress)).Location);
            Assert.Null(Ip2RegionProvider.Parse(empty.Search(namedAddress)).Network);
        }

        var mixedPath = _files.Write("mixed.xdb", ReaderFixtures.XdbWithEmptyRange(family, "Japan|0|Tokyo|0|JP"));
        using var mixed = Ip2RegionProvider.OpenSearcher(mixedPath, addressFamily);
        Assert.Null(Ip2RegionProvider.Parse(mixed.Search(emptyAddress)).Location);
        Assert.Equal("Tokyo", Ip2RegionProvider.Parse(mixed.Search(namedAddress)).Location?.City?.Original);
    }

    [Fact]
    public void Cleanup_PreservesProviderSemantics()
    {
        var result = Ip2RegionProvider.Parse(" China | 0 | | ISP | cn ");
        Assert.Equal("CN", result.Location?.CountryCode);
        Assert.Equal("China", result.Location?.Country?.Original);
        Assert.Null(result.Location?.Region);
        Assert.Null(result.Location?.City);
        Assert.Equal("ISP", result.Network?.Isp);
        Assert.Equal(new ProviderRecord(null, null), Ip2RegionProvider.Parse("0|0|0|0|0"));
        Assert.Equal(new ProviderRecord(null, new NetworkRecord("ISP")), Ip2RegionProvider.Parse("0|0|0|ISP|0"));
        Assert.Null(Ip2RegionProvider.Parse("A|B|C|0|ABC").Location?.CountryCode);

        using var file = TestQqwryDatabase.WriteTempFile(TestQqwryDatabase.CreateNormalDb("Example", " CZ88.NET ", true));
        var qq = new QqwryDbProvider(file.Path, NullLogger<QqwryDbProvider>.Instance);
        Assert.Null(qq.LookupBoth(IPAddress.Parse("1.1.1.8")).Network);
        Assert.False(qq.Supports(AddressFamily.InterNetworkV6));
        Assert.Throws<NotSupportedException>(() => qq.LookupBoth(V6));
    }

    [Fact]
    public void ManagedFiles_UseOnlyCurrentVersionInOwnDirectory()
    {
        var cityDir = Directory.CreateDirectory(Path.Combine(_files.Root, ProviderIds.City));
        _files.Write("outside.mmdb", ReaderFixtures.City());
        var metadata = Path.Combine(cityDir.FullName, "metadata.json");
        File.WriteAllText(metadata, """{"currentFile":"../outside.mmdb"}""");
        using (var invalid = Open()) Assert.False(invalid.HasAnyAvailable);

        File.WriteAllBytes(Path.Combine(cityDir.FullName, "2026-12.mmdb"), ReaderFixtures.City());
        File.WriteAllText(metadata, """{"currentFile":"2026-12.mmdb"}""");
        using var active = Open();
        Assert.True(active.HasAnyAvailable);
    }

    [Fact]
    public async Task XdbActivation_NewQueriesProceedWhileOldReaderDrains()
    {
        var token = TestContext.Current.CancellationToken;
        var file = new DatabaseFile(_files.Root, null, null, AddressFamily.InterNetwork);
        using var database = new LocalDatabase<IP2Region.Net.XDB.Searcher>(file, ".xdb",
            path => Ip2RegionProvider.OpenSearcher(path, file.Family), NullLogger.Instance,
            ProviderIds.Ip2Region, new(), TimeProvider.System);

        DownloadState Candidate(string city)
        {
            var bytes = ReaderFixtures.Xdb(4, $"Japan|0|{city}|0|JP");
            return new(_files.Write(city + ".tmp", bytes), Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        database.Activate(Candidate("Tokyo"));
        var first = database.Info.Path;
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = Task.Run(() => database.Read(reader =>
        {
            entered.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), token));
            return reader.Search(V4);
        }), token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        var activation = Task.Run(() => database.Activate(Candidate("Kyoto")), token);
        try
        {
            Assert.True(SpinWait.SpinUntil(() => database.Info.Path != first, TimeSpan.FromSeconds(5)));
            Assert.False(activation.IsCompleted);
            Assert.Contains("Kyoto", database.Read(reader => reader.Search(V4)));
        }
        finally
        {
            release.Set();
        }
        Assert.Contains("Tokyo", await read);
        await activation;
        database.Activate(Candidate("Osaka"));
        Assert.False(File.Exists(first));
        Assert.Contains("Osaka", database.Read(reader => reader.Search(V4)));
    }

    [Fact]
    public async Task Disposal_WaitsForInFlightRead()
    {
        var file = new DatabaseFile(_files.Root, _files.Write("test.mmdb", [1]), null, AddressFamily.Unspecified);
        using var stream = new MemoryStream();
        using var database = new LocalDatabase<MemoryStream>(file, ".mmdb", _ => stream, NullLogger.Instance,
            ProviderIds.City, new(), TimeProvider.System);
        var token = TestContext.Current.CancellationToken;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var read = Task.Run(() => database.Read(reader =>
        {
            entered.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10), token));
            return reader.CanRead;
        }), token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        var close = Task.Run(() =>
        {
            disposing.SetResult();
            database.Dispose();
        }, token);
        await disposing.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        release.Set();
        Assert.True(await read);
        await close;
        Assert.False(stream.CanRead);
    }

    [Fact]
    public void SharedReaders_ParallelResultsMatchAndDisposalIsIdempotent()
    {
        WriteDefaults();
        using var set = Open();
        var xdb = set.All.OfType<ICombinedProvider>().Single();
        var city = set.All.OfType<DbIpCityProvider>().Single();
        var asn = set.All.OfType<DbIpAsnProvider>().Single();
        var paths = set.GetFileInfos().Select(f => f.Path).ToArray();
        var inputs = new[] { V4, V6, IPAddress.Parse("223.5.5.5"), IPAddress.Parse("2606:4700:4700::1111") };
        var expected = inputs.Select(xdb.LookupBoth).ToArray();
        Parallel.For(0, 10000, new ParallelOptions
        {
            MaxDegreeOfParallelism = 8,
            CancellationToken = TestContext.Current.CancellationToken
        }, i =>
        {
            var index = i % inputs.Length;
            Assert.Equal(expected[index], xdb.LookupBoth(inputs[index]));
            Assert.Equal("CN", city.LookupLocation(inputs[index])?.CountryCode);
            Assert.Equal(uint.MaxValue, asn.LookupNetwork(inputs[index])?.Asn);
        });
        set.Dispose();
        Assert.All(set.GetFileInfos(), file => Assert.False(file.IsAvailable));
        Assert.Throws<InvalidOperationException>(() => city.LookupLocation(V4));
        foreach (var path in paths)
        {
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
    }
}
