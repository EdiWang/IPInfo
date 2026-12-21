using IPInfo.Configuration;
using IPInfo.DatabaseManagement;
using IPInfo.Providers;
using IPInfo.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Xunit;
using static IPInfo.Providers.ProviderIds;

namespace IPInfo.Tests;

public sealed class IpDatabaseUpdaterTests : IDisposable
{
    private const string V4 = "ip2region-v4";
    private const string V6 = "ip2region-v6";
    private readonly ReaderFixtures _files = new();
    private readonly IpInfoOptions _options = new();
    private readonly Clock _clock = new();
    private readonly FakeHttp _http = new();
    private IpDatabaseProviderCollection? _providers;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private string CityPath => Path.Combine(_files.Root, City, "incoming", "candidate.mmdb");
    private string QqPath => Path.Combine(_files.Root, "qqwry.dat");

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public bool FastTimeout { get; set; }
        public bool FastSchedule { get; set; }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, FastTimeout || FastSchedule && dueTime == TimeSpan.FromHours(24)
                ? TimeSpan.FromMilliseconds(30) : dueTime, period);
    }

    private sealed class FakeHttp : HttpMessageHandler, IHttpClientFactory
    {
        public ConcurrentQueue<string> Requests { get; } = new();
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            Requests.Enqueue(message.RequestUri!.AbsoluteUri);
            return Respond(message, token);
        }
    }

    private DatabaseUpdates Create()
    {
        _options.IpDatabases.DataDirectory = _files.Root;
        var catalog = new ProviderCatalog(_options.IpDatabases);
        _providers = new(catalog, NullLoggerFactory.Instance);
        return new(catalog, Options.Create(_options), _providers, new DatabaseDownloader(_http, _clock),
            _clock, NullLogger<DatabaseUpdates>.Instance);
    }

    public void Dispose()
    {
        _providers?.Dispose();
        _http.Dispose();
        _files.Dispose();
    }

    private static Task<HttpResponseMessage> Bytes(byte[] data, string? etag = null)
    {
        var result = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        if (etag is not null) result.Headers.ETag = new EntityTagHeaderValue(etag);
        return Task.FromResult(result);
    }

    private static byte[] Gzip(byte[] source)
    {
        using var stream = new MemoryStream();
        using (var zip = new GZipStream(stream, CompressionLevel.Fastest, true)) zip.Write(source);
        return stream.ToArray();
    }

    private static Task<HttpResponseMessage> Status(HttpStatusCode code) => Task.FromResult(new HttpResponseMessage(code));
    private static byte[] Xdb(int family) => ReaderFixtures.Xdb(family, "Japan|0|Tokyo|0|JP");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Offline_DeniesEvenForcedRequestsAndCreatesNoFiles(bool automatic)
    {
        _options.DatabaseUpdate.Enabled = false;
        _options.DatabaseUpdate.Automatic = automatic;
        var updates = Create();
        Assert.Empty(updates.AutomaticKeys);
        foreach (var key in new[] { City, Asn, V4, V6, Qqwry })
            Assert.Equal(UpdateResult.Denied, (await updates.RunAsync(key, false, true, Token)).Result);
        Assert.Empty(_http.Requests);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_files.Root));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task SchedulingSwitches_DoNotForbidManualUpdates(bool automatic, bool autoUpdate)
    {
        _options.DatabaseUpdate.Automatic = automatic;
        _options.IpDatabases.Providers.Ip2Region.AutoUpdate = autoUpdate;
        _options.IpDatabases.Providers.DbIpCityLite.Enabled = false;
        _options.IpDatabases.Providers.DbIpAsnLite.Enabled = false;
        var updates = Create();
        Assert.Empty(updates.AutomaticKeys);
        Assert.Equal(UpdateResult.Denied, (await updates.RunAsync(V4, true, false, Token)).Result);
        Assert.Equal(UpdateResult.Denied, (await updates.RunAsync(City, false, true, Token)).Result);
        Assert.Empty(_http.Requests);
        _http.Respond = (_, _) => Bytes(Xdb(4));
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(V4, false, true, Token)).Result);
    }

    [Fact]
    public async Task FixedPaths_AreNeverWrittenAndFamiliesAreIndependent()
    {
        var path = _files.Write("external.xdb", Xdb(4));
        _options.IpDatabases.Providers.Ip2Region.IPv4Path = path;
        _options.IpDatabases.Providers.Ip2Region.IPv6DownloadUrl = "https://test.invalid/ipv6";
        var updates = Create();
        Assert.Equal([City, V6, Asn], updates.AutomaticKeys);
        Assert.Equal(UpdateResult.Denied, (await updates.RunAsync(V4, false, true, Token)).Result);
        _http.Respond = (_, _) => Bytes(Xdb(6));
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(V6, true, false, Token)).Result);
        Assert.Equal("https://test.invalid/ipv6", Assert.Single(_http.Requests));
        Assert.Equal(Xdb(4), File.ReadAllBytes(path));
        Assert.Single(Directory.EnumerateFiles(_files.Root));
    }

    [Theory]
    [InlineData(City, "city")]
    [InlineData(Asn, "asn")]
    public async Task Monthly_ChecksUncompressedHashAndSkipsCurrentMonth(string id, string product)
    {
        var updates = Create();
        var data = id == City ? ReaderFixtures.City() : ReaderFixtures.Asn();
        var url = $"https://download.db-ip.com/free/{id}-2026-01.mmdb.gz";
        var sha1 = Convert.ToHexString(SHA1.HashData(data));
        var html = $"SHA1SUM</dt><dd>{new string('0', 40)}</dd><a>CSV</a>SHA1SUM</dt><dd class='small'>{sha1}</dd><a href='{url}'>";
        _http.Respond = (request, _) => request.RequestUri!.AbsoluteUri == url
            ? Bytes(Gzip(data)) : Bytes(Encoding.UTF8.GetBytes(html));
        var first = await updates.RunAsync(id, true, false, Token);
        Assert.Equal(UpdateResult.Downloaded, first.Result);
        Assert.Equal(TimeSpan.FromDays(1), first.Delay);
        Assert.Equal(UpdateResult.Unchanged, (await updates.RunAsync(id, true, false, Token)).Result);
        Assert.Equal([url, $"https://db-ip.com/db/download/ip-to-{product}-lite"], _http.Requests);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(_files.Root, id, "incoming", "candidate.mmdb")));
        Assert.Equal(UpdateResult.Unchanged, (await updates.RunAsync(id, false, true, Token)).Result);
        Assert.Equal(4, _http.Requests.Count);
    }

    [Fact]
    public async Task ColdJanuary_UsesDecemberOn404_ThenKeepsUsableFile()
    {
        _options.IpDatabases.Providers.DbIpCityLite.DownloadUrl = "https://test.invalid/{yyyy}/{MM}/city-{yyyy-MM}.gz";
        var updates = Create();
        _http.Respond = (request, _) => request.RequestUri!.AbsolutePath.StartsWith("/2025/")
            ? Bytes(Gzip(ReaderFixtures.City())) : Status(HttpStatusCode.NotFound);
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(City, true, false, Token)).Result);
        Assert.Equal(UpdateResult.Unchanged, (await updates.RunAsync(City, true, false, Token)).Result);
        Assert.Equal(["https://test.invalid/2026/01/city-2026-01.gz", "https://test.invalid/2025/12/city-2025-12.gz",
            "https://test.invalid/2026/01/city-2026-01.gz"], _http.Requests);
        Assert.Equal(ReaderFixtures.City(), File.ReadAllBytes(CityPath));
    }

    [Fact]
    public async Task ChecksumPage404_DoesNotTriggerPreviousMonthDownload()
    {
        var updates = Create();
        _http.Respond = (request, _) => request.RequestUri!.Host == "db-ip.com"
            ? Status(HttpStatusCode.NotFound) : Bytes(Gzip(ReaderFixtures.City()));
        Assert.Equal(UpdateResult.Failed, (await updates.RunAsync(City, true, false, Token)).Result);
        Assert.Equal(2, _http.Requests.Count);
        Assert.False(File.Exists(CityPath));
    }

    [Fact]
    public async Task OlderXdbBuild_CannotReplaceNewerFileEvenWhenForced()
    {
        var updates = Create();
        var path = Path.Combine(_files.Root, Ip2Region, "ipv4", "incoming", "candidate.xdb");
        var current = Xdb(4);
        current[4] = 2;
        _http.Respond = (_, _) => Bytes(current);
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(V4, true, false, Token)).Result);
        _http.Respond = (_, _) => Bytes(Xdb(4));
        Assert.Equal(UpdateResult.Failed, (await updates.RunAsync(V4, false, true, Token)).Result);
        Assert.Equal(current, File.ReadAllBytes(path));
    }

    [Fact]
    public async Task ConfiguredSingleSlot_SerializesUpdatesAndHonorsCustomInterval()
    {
        _options.DatabaseUpdate.DefaultIntervalHours = 9;
        _options.DatabaseUpdate.MaxConcurrentUpdates = 1;
        var updates = Create();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.Respond = async (request, token) =>
        {
            await release.Task.WaitAsync(token);
            return await Bytes(Xdb(request.RequestUri!.AbsolutePath.EndsWith("v4.xdb") ? 4 : 6));
        };
        var v4 = updates.RunAsync(V4, true, false, Token);
        var v6 = updates.RunAsync(V6, true, false, Token);
        var running = _http.Requests.Count;
        release.SetResult();
        var results = await Task.WhenAll(v4, v6);
        Assert.Equal(1, running);
        Assert.Equal(2, _http.Requests.Count);
        Assert.All(results, item => Assert.Equal(new UpdateAttempt(UpdateResult.Downloaded, TimeSpan.FromHours(9)), item));
    }

    [Fact]
    public async Task ActiveCurrentMonth_AvoidsDownloadAfterRestart()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_files.Root, City)).FullName;
        File.WriteAllBytes(Path.Combine(dir, "2026-01.mmdb"), ReaderFixtures.City());
        File.WriteAllText(Path.Combine(dir, "metadata.json"), """{"currentFile":"2026-01.mmdb"}""");
        var updates = Create();
        Assert.Equal(UpdateResult.Unchanged, (await updates.RunAsync(City, true, false, Token)).Result);
        Assert.Empty(_http.Requests);
    }

    [Theory]
    [InlineData("compressed-hash")]
    [InlineData("wrong-product")]
    [InlineData("truncated")]
    [InlineData("bad-crc")]
    [InlineData("html")]
    [InlineData("oversized")]
    [InlineData("no-checksum")]
    public async Task InvalidDownload_PreservesPreviousFileAndCleansTemporaryFiles(string problem)
    {
        var updates = Create();
        var data = ReaderFixtures.City();
        var zip = Gzip(data);
        var hash = Convert.ToHexString(SHA1.HashData(data));
        _http.Respond = (request, _) =>
        {
            if (request.RequestUri!.Host == "db-ip.com")
                return Bytes(Encoding.UTF8.GetBytes($"SHA1SUM</dt><dd>{hash}</dd>https://download.db-ip.com/free/dbip-city-lite-2026-01.mmdb.gz"));
            return Bytes(zip);
        };
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(City, true, false, Token)).Result);
        switch (problem)
        {
            case "compressed-hash": hash = Convert.ToHexString(SHA1.HashData(zip)); break;
            case "wrong-product":
                zip = Gzip(ReaderFixtures.Asn());
                hash = Convert.ToHexString(SHA1.HashData(ReaderFixtures.Asn()));
                break;
            case "truncated": zip = zip[..^1]; break;
            case "bad-crc": zip[^8]++; break;
            case "html": zip = "<html>"u8.ToArray(); break;
            case "oversized": BitConverter.GetBytes(uint.MaxValue).CopyTo(zip, zip.Length - 4); break;
            case "no-checksum": hash = ""; break;
        }
        var failure = await updates.RunAsync(City, false, true, Token);
        Assert.Equal(UpdateResult.Failed, failure.Result);
        Assert.InRange(failure.Delay.TotalMinutes, 54, 66);
        Assert.Equal(data, File.ReadAllBytes(CityPath));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(CityPath)!));
    }

    [Fact]
    public async Task Xdb_UsesValidatorsFallsBackToHashAndRejectsWrongFamily()
    {
        var updates = Create();
        _http.Respond = (_, _) => Bytes(Xdb(4), "\"v1\"");
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(V4, true, false, Token)).Result);
        string? conditional = null;
        _http.Respond = (request, _) =>
        {
            conditional = request.Headers.IfNoneMatch.SingleOrDefault()?.Tag;
            return Status(HttpStatusCode.NotModified);
        };
        Assert.Equal(UpdateResult.Unchanged, (await updates.RunAsync(V4, true, false, Token)).Result);
        Assert.Equal("\"v1\"", conditional);
        _http.Respond = (_, _) => Bytes(Xdb(4));
        Assert.Equal(UpdateResult.Unchanged, (await updates.RunAsync(V4, true, false, Token)).Result);
        _http.Respond = (_, _) => Bytes(Xdb(6));
        Assert.Equal(UpdateResult.Failed, (await updates.RunAsync(V4, true, false, Token)).Result);
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(V6, true, false, Token)).Result);
    }

    [Fact]
    public async Task Qqwry_ChecksReleaseDigestAndReloadsOnlyValidData()
    {
        var qq = _options.IpDatabases.Providers.Qqwry;
        qq.Enabled = qq.AutoUpdate = true;
        var updates = Create();
        var bytes = TestQqwryDatabase.CreateNormalDb("Test", "Carrier", true);
        var digest = new string('0', 64);
        _http.Respond = (request, _) => request.RequestUri!.Host == "api.github.com"
            ? Bytes(Encoding.UTF8.GetBytes($$"""{"tag_name":"20260102","assets":[{"name":"qqwry.dat","digest":"sha256:{{digest}}"}]}"""))
            : Bytes(bytes);
        Assert.Equal(UpdateResult.Failed, (await updates.RunAsync(Qqwry, true, false, Token)).Result);
        Assert.False(File.Exists(QqPath));
        digest = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(Qqwry, true, false, Token)).Result);
        Assert.Equal(UpdateResult.Unchanged, (await updates.RunAsync(Qqwry, true, false, Token)).Result);
        Assert.Equal(5, _http.Requests.Count);
        Assert.True(_providers!.HasAnyAvailable);
        Assert.Equal(bytes, File.ReadAllBytes(QqPath));
    }

    [Fact]
    public async Task CustomQqwry_RejectsPaddedGarbageAndNeverContactsGithub()
    {
        var qq = _options.IpDatabases.Providers.Qqwry;
        qq.Enabled = qq.AutoUpdate = true;
        qq.DownloadUrl = "https://test.invalid/data";
        var previous = TestQqwryDatabase.CreateNormalDb("Test", "Original", true);
        File.WriteAllBytes(QqPath, previous);
        var updates = Create();
        _http.Respond = (_, _) => Bytes(new byte[previous.Length]);
        Assert.Equal(UpdateResult.Failed, (await updates.RunAsync(Qqwry, true, false, Token)).Result);
        Assert.Equal(qq.DownloadUrl, Assert.Single(_http.Requests));
        Assert.Equal(previous, File.ReadAllBytes(QqPath));
    }

    [Fact]
    public async Task ConcurrentAttempts_RespectSlotsAndFileGate()
    {
        var updates = Create();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.Respond = async (request, token) =>
        {
            await release.Task.WaitAsync(token);
            if (request.RequestUri!.AbsolutePath.EndsWith("v6.xdb")) return await Bytes(Xdb(6));
            return await Status(HttpStatusCode.InternalServerError);
        };
        var jobs = updates.AutomaticKeys.Select(key => updates.RunAsync(key, true, false, Token)).ToArray();
        try
        {
            Assert.Equal(2, _http.Requests.Count);
            Assert.Contains("dbip-city", _http.Requests.First());
            Assert.Contains("v4.xdb", _http.Requests.Last());
            Assert.Equal(UpdateResult.Busy, (await updates.RunAsync(V4, false, true, Token)).Result);
        }
        finally
        {
            release.SetResult();
        }
        var results = await Task.WhenAll(jobs);
        Assert.Equal(4, _http.Requests.Count);
        Assert.Equal(3, results.Count(r => r.Result == UpdateResult.Failed));
        Assert.Equal(UpdateResult.Downloaded, results[2].Result);
    }

    [Fact]
    public async Task HostedService_RechecksOnIntervalAndStopsWithoutWaitingForNextRun()
    {
        _options.IpDatabases.Providers.DbIpCityLite.Enabled = false;
        _options.IpDatabases.Providers.DbIpAsnLite.Enabled = false;
        _options.IpDatabases.Providers.Ip2Region.IPv6Path = _files.Write("external.xdb", Xdb(6));
        var updates = Create();
        _clock.FastSchedule = true;
        var rechecked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.Respond = (request, _) =>
        {
            if (request.Headers.IfNoneMatch.Count == 0) return Bytes(Xdb(4), "\"first\"");
            _clock.FastSchedule = false;
            rechecked.SetResult();
            return Status(HttpStatusCode.NotModified);
        };
        using var service = new IpDatabaseUpdater(updates, _clock);
        await service.StartAsync(Token);
        await rechecked.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        await service.StopAsync(Token).WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(2, _http.Requests.Count);
    }

    [Fact]
    public async Task Shutdown_CancelsActiveRequestsAndQueuedWork()
    {
        var updates = Create();
        var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.Respond = async (_, token) =>
        {
            active.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return await Status(HttpStatusCode.OK);
        };
        using var service = new IpDatabaseUpdater(updates, _clock);
        await service.StartAsync(Token);
        await active.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        await service.StopAsync(Token).WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.InRange(_http.Requests.Count, 1, 2);
        _http.Respond = (_, _) => Bytes(Xdb(4));
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(V4, false, true, Token)).Result);
    }

    [Fact]
    public async Task TimeoutIsRetriedAndSuccessResetsFailures()
    {
        var updates = Create();
        _clock.FastTimeout = true;
        _http.Respond = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return await Status(HttpStatusCode.OK);
        };
        var failure = await updates.RunAsync(V4, true, false, Token).WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(UpdateResult.Failed, failure.Result);
        Assert.InRange(failure.Delay.TotalSeconds, 54, 66);
        _clock.FastTimeout = false;
        _http.Respond = (_, _) => Bytes(Xdb(4));
        Assert.Equal(UpdateResult.Downloaded, (await updates.RunAsync(V4, true, false, Token)).Result);
        _http.Respond = (_, _) => Status(HttpStatusCode.ServiceUnavailable);
        Assert.InRange((await updates.RunAsync(V4, true, false, Token)).Delay.TotalMinutes, 54, 66);
    }

    [Theory]
    [InlineData(false, 1, 1)]
    [InlineData(false, 2, 5)]
    [InlineData(false, 3, 15)]
    [InlineData(false, 4, 30)]
    [InlineData(false, 5, 60)]
    [InlineData(true, 1, 60)]
    [InlineData(true, 2, 360)]
    [InlineData(true, 3, 720)]
    [InlineData(true, 4, 1440)]
    public void RetrySchedule_UsesJitter(bool warm, int attempt, int minutes)
    {
        var delay = DatabaseUpdates.RetryDelay(attempt, warm, TimeSpan.FromDays(1), null);
        Assert.InRange(delay.TotalMinutes, minutes * 0.9, minutes * 1.1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetryAfter_SetsMinimumDelay(bool absolute)
    {
        var updates = Create();
        _http.Respond = (_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = absolute ? new(_clock.Now.AddHours(4)) : new(TimeSpan.FromHours(4));
            return Task.FromResult(response);
        };
        Assert.Equal(TimeSpan.FromHours(4), (await updates.RunAsync(V4, true, false, Token)).Delay);
        _http.Respond = (_, _) => Status(HttpStatusCode.Unauthorized);
        Assert.True((await updates.RunAsync(V4, true, false, Token)).Delay.TotalHours >= 21);
    }

    [Fact]
    public async Task LastModifiedIsUsedOnlyForOrdinaryChecks()
    {
        var updates = Create();
        _http.Respond = async (_, _) =>
        {
            var response = await Bytes(Xdb(4));
            response.Content.Headers.LastModified = _clock.Now;
            return response;
        };
        await updates.RunAsync(V4, true, false, Token);
        var dates = new List<DateTimeOffset?>();
        _http.Respond = (request, _) =>
        {
            dates.Add(request.Headers.IfModifiedSince);
            return Status(HttpStatusCode.NotModified);
        };
        Assert.Equal(UpdateResult.Unchanged, (await updates.RunAsync(V4, true, false, Token)).Result);
        Assert.Equal(UpdateResult.Failed, (await updates.RunAsync(V4, false, true, Token)).Result);
        Assert.Equal([_clock.Now, null], dates);
    }

    [Fact]
    public async Task SizeLimits_RejectStreamingOverflowAndShortHttpBodies()
    {
        using var input = new MemoryStream(new byte[20]);
        using var output = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => DownloadContent.CopyAsync(input, output, 10, Token));
        Assert.Empty(output.ToArray());
        using var content = new ByteArrayContent(new byte[20]);
        content.Headers.ContentLength = 40;
        await Assert.ThrowsAsync<InvalidDataException>(() => DownloadContent.MetadataAsync(content, Token));
    }
}
