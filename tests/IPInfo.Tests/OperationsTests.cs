using IPInfo.DatabaseManagement;
using IPInfo.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace IPInfo.Tests;

public sealed class OperationsTests : IDisposable
{
    private readonly ReaderFixtures _files = new();
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    public void Dispose() => _files.Dispose();

    private WebApplicationFactory<Program> Host(Action<IWebHostBuilder>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("IPINFO_INSTANCE", Guid.NewGuid().ToString("N"))
                .UseSetting("DatabaseUpdate:Enabled", "false")
                .UseSetting("IpDatabases:DataDirectory", _files.Root)
                .UseSetting("ForwardedHeaders:Mode", "TrustAll");
            configure?.Invoke(builder);
        });

    [Theory]
    [InlineData("empty", "Unhealthy")]
    [InlineData("asn", "Unhealthy")]
    [InlineData("city", "Degraded")]
    [InlineData("ipv4", "Degraded")]
    [InlineData("require-v4", "Degraded")]
    [InlineData("require-v6", "Unhealthy")]
    [InlineData("require-xdb", "Unhealthy")]
    [InlineData("require-asn", "Unhealthy")]
    [InlineData("all", "Healthy")]
    public async Task ReadinessAndMetadata_Agree(string scenario, string expected)
    {
        using var factory = Host(b =>
        {
            if (scenario is "all" or "asn")
                b.UseSetting("IpDatabases:Providers:DbIpAsnLite:Path", _files.Write("private-asn.mmdb", ReaderFixtures.Asn()));
            if (scenario is "all" or "city")
                b.UseSetting("IpDatabases:Providers:DbIpCityLite:Path", _files.Write("private-city.mmdb", ReaderFixtures.City()));
            if (scenario is not ("empty" or "asn" or "city"))
                b.UseSetting("IpDatabases:Providers:Ip2Region:IPv4Path", _files.Write("private.xdb",
                    ReaderFixtures.Xdb(4, "Japan|0|Tokyo|0|JP")));
            if (scenario == "all")
                b.UseSetting("IpDatabases:Providers:Ip2Region:IPv6Path", _files.Write("private6.xdb",
                    ReaderFixtures.Xdb(6, "Japan|0|Tokyo|0|JP")));
            else
                b.UseSetting("IpDatabases:Providers:Ip2Region:IPv6DownloadUrl", "https://private.invalid/data?token=secret");
            if (scenario is "require-v4" or "require-v6")
                b.UseSetting("HealthChecks:RequiredIpVersions:0", scenario[^1].ToString());
            if (scenario is "require-xdb" or "require-asn")
                b.UseSetting("HealthChecks:RequiredProviders:0", scenario == "require-xdb" ? "ip2region" : "dbip-asn-lite");
        });
        using var client = factory.CreateClient();
        var live = await client.GetFromJsonAsync<JsonElement>("/health/live", Token);
        Assert.Equal("Healthy", live.GetProperty("status").GetString());
        using var ready = await client.GetAsync("/health/ready", Token);
        Assert.Equal(expected == "Unhealthy" ? 503 : 200, (int)ready.StatusCode);
        var body = await ready.Content.ReadFromJsonAsync<JsonElement>(Token);
        Assert.Equal(expected, body.GetProperty("status").GetString());
        Assert.Single(body.EnumerateObject());
        var report = await client.GetFromJsonAsync<JsonElement>("/db-info", Token);
        Assert.Equal(expected, report.GetProperty("status").GetString());
        Assert.DoesNotContain("private", report.GetRawText());
        Assert.DoesNotContain("secret", report.GetRawText());
        var files = report.GetProperty("databases");
        Assert.Equal(4, files.GetArrayLength());
        Assert.Equal("CC BY 4.0", files[0].GetProperty("license").GetString());
        Assert.Equal(4, files[2].GetProperty("ipVersions")[0].GetInt32());
        Assert.Equal(6, files[3].GetProperty("ipVersions")[0].GetInt32());
        if (scenario == "city")
        {
            Assert.True(files[0].GetProperty("stale").GetBoolean());
            Assert.Equal(JsonValueKind.Null, files[0].GetProperty("installedUtc").ValueKind);
        }
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string url, string address)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("X-Forwarded-For", address);
        return client.SendAsync(request, Token);
    }

    [Fact]
    public async Task DamagedMetadata_DoesNotExposeUnverifiedVersionOrPaths()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_files.Root, "dbip-city-lite"));
        File.WriteAllText(Path.Combine(dir.FullName, "metadata.json"),
            """{"currentFile":"../private.mmdb","version":"private-token","eTag":"private-value"}""");
        using var factory = Host();
        using var client = factory.CreateClient();
        var body = await client.GetStringAsync("/db-info", Token);
        Assert.DoesNotContain("private", body);
    }

    [Fact]
    public async Task GlobalLimit_SpansClientsAndRoutes_ExemptsProbes()
    {
        using var factory = Host(b => b.UseSetting("RateLimiting:GlobalPerSecond", "2"));
        using var client = factory.CreateClient();
        using var plain = await Send(client, "/ip/plain", "1.1.1.1");
        using var details = await Send(client, "/ip/127.0.0.1?details=true", "2.2.2.2");
        using var metadata = await Send(client, "/db-info", "3.3.3.3");
        Assert.True(plain.IsSuccessStatusCode && details.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, metadata.StatusCode);
        Assert.NotNull(metadata.Headers.RetryAfter);
        Assert.Equal("application/problem+json", metadata.Content.Headers.ContentType?.MediaType);
        using var live = await client.GetAsync("/health/live", Token);
        using var ready = await client.GetAsync("/health/ready", Token);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    [Theory]
    [InlineData(64, "2001:db8::2", 429)]
    [InlineData(65, "2001:db8:0:0:8000::1", 200)]
    [InlineData(65, "2001:db8:0:0:4000::1", 429)]
    [InlineData(128, "2001:db8::2", 200)]
    public async Task PrefixAffectsOnlyRateLimit(int prefix, string next, int status)
    {
        using var factory = Host(b => b.UseSetting("RateLimiting:IPv6PrefixLength", prefix.ToString())
            .UseSetting("RateLimiting:PerIpPerSecond", "1"));
        using var client = factory.CreateClient();
        using var plain = await Send(client, "/ip/plain", "2001:db8::1");
        Assert.Equal("2001:db8::1", await plain.Content.ReadAsStringAsync(Token));
        using var info = await Send(client, "/db-info", next);
        Assert.Equal(status, (int)info.StatusCode);
    }

    private sealed class LogCapture : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public ILogger CreateLogger(string categoryName) => this;
        public bool IsEnabled(LogLevel logLevel) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Dispose() { }
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, error));
    }

    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, false, true, false, true)]
    public async Task Logs_RespectIndependentPrivacyFlags(bool enabled, bool caller, bool query, bool place, bool agent)
    {
        using var factory = Host(b => b.UseSetting("QueryLogging:Enabled", enabled.ToString())
            .UseSetting("QueryLogging:IncludeClientIp", caller.ToString())
            .UseSetting("QueryLogging:IncludeQueryIp", query.ToString())
            .UseSetting("QueryLogging:IncludeLocation", place.ToString())
            .UseSetting("QueryLogging:IncludeUserAgent", agent.ToString())
            .UseSetting("IpDatabases:Providers:DbIpCityLite:Path", _files.Write("city.mmdb", ReaderFixtures.City())));
        using var client = factory.CreateClient();
        var capture = new LogCapture();
        factory.Services.GetRequiredService<ILoggerFactory>().AddProvider(capture);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("UniqueAgent/1");
        using var response = await Send(client, "/ip/8.8.8.8?secret=hidden-value", "1.2.3.4");
        Assert.True(response.IsSuccessStatusCode);
        var logs = string.Join(" ", capture.Messages);
        Assert.Equal(enabled, logs.Contains("Lookup found="));
        Assert.Equal(caller, logs.Contains("1.2.3.4"));
        Assert.Equal(query, logs.Contains("8.8.8.8"));
        Assert.Equal(place, logs.Contains("Hangzhou"));
        Assert.Equal(agent, logs.Contains("UniqueAgent"));
        Assert.DoesNotContain("hidden-value", logs);
    }

    [Fact]
    public async Task Metrics_ObserveHostWithoutAddressTags()
    {
        using var http = new FakeHttp();
        using var factory = Host(b => b.UseSetting("RateLimiting:GlobalPerSecond", "1")
            .UseSetting("DatabaseUpdate:Enabled", "true")
            .UseSetting("DatabaseUpdate:Automatic", "false")
            .ConfigureServices(s => s.AddSingleton<IHttpClientFactory>(http)));
        using var client = factory.CreateClient();
        var scope = factory.Services.GetRequiredService<IMeterFactory>();
        var names = new ConcurrentQueue<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == "IPInfo" && instrument.Meter.Scope == scope)
                l.EnableMeasurementEvents(instrument);
        };
        void Record<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
        {
            foreach (var tag in tags) Assert.True(tag.Key is "database" or "status");
            names.Enqueue(instrument.Name);
        }
        listener.SetMeasurementEventCallback<long>(Record);
        listener.SetMeasurementEventCallback<double>(Record);
        listener.SetMeasurementEventCallback<int>(Record);
        listener.Start();
        using var lookup = await client.GetAsync("/ip/8.8.8.8", Token);
        using var limited = await client.GetAsync("/db-info", Token);
        await factory.Services.GetRequiredService<DatabaseUpdates>().RunAsync("dbip-city-lite", false, true, Token);
        listener.RecordObservableInstruments();
        foreach (var metric in new[] { "lookups", "lookup.duration", "rate_limit.rejections", "update.failures", "database.available" })
            Assert.Contains("ipinfo." + metric, names);
    }
}
