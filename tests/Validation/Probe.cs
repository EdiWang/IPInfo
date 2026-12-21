#:property TargetFramework=net10.0
#:property PublishAot=false
#:property UseAppHost=false

// Standalone, opt-in Linux lab tool. No dependency on the production project.
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

if (args is ["mirror", var directory])
{
    var files = new[] { "city.mmdb.gz", "asn.mmdb.gz", "4.xdb", "6.xdb" }
        .ToDictionary(name => "/" + name, name => File.ReadAllBytes(Path.Combine(directory, name)));
    using var server = new HttpListener();
    server.Prefixes.Add("http://127.0.0.1:9191/");
    server.Start();
    Console.WriteLine("Mirror ready");
    while (true)
    {
        var context = await server.GetContextAsync();
        using var response = context.Response;
        var path = context.Request.Url!.AbsolutePath;
        if (!files.TryGetValue(path, out var bytes))
        {
            response.StatusCode = 404;
            continue;
        }
        Console.WriteLine($"{DateTime.UtcNow:O} {path}");
        if (path.EndsWith(".xdb"))
        {
            // Change only reserved header padding in disposable copies.
            if (File.Exists("/tmp/alternate"))
            {
                bytes = (byte[])bytes.Clone();
                bytes[255] ^= 1;
            }
            if (File.Exists("/tmp/truncated")) bytes = bytes[..128];
        }
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }
}

using var http = new HttpClient(new HttpClientHandler { UseProxy = false })
{
    BaseAddress = new Uri("http://127.0.0.1:8080"),
    Timeout = TimeSpan.FromSeconds(5)
};

if (args is ["watch", var interval])
{
    // These datasets have identical records across the padding-only switches.
    var paths = new[] { "/ip/8.8.8.8?details=true", "/ip/2400:3200::1?details=true&lang=zh-CN" };
    var originals = await Task.WhenAll(paths.Select(path => http.GetStringAsync(path)));
    foreach (var body in originals)
    {
        using var json = JsonDocument.Parse(body);
        Require(json.RootElement.GetProperty("sources").EnumerateArray().Any(source =>
            source.GetProperty("provider").GetString() == "ip2region" &&
            source.GetProperty("status").GetString() == "found"), "missing ip2region hit");
    }
    var durationSeconds = int.Parse(interval);
    var clock = Stopwatch.StartNew();
    int reads = 0;
    Console.WriteLine($"Watching {DateTime.UtcNow:O}");
    while (clock.Elapsed.TotalSeconds < durationSeconds)
    {
        var i = reads % 2;
        Require(await http.GetStringAsync(paths[i]) == originals[i], "response changed during activation");
        reads++;
    }
    Console.WriteLine($"Verified {reads} detailed responses at {DateTime.UtcNow:O}");
    return 0;
}

if (args is ["check"])
{
    var report = await http.GetFromJsonAsync<JsonElement>("/db-info");
    var databases = report.GetProperty("databases");
    Require(report.GetProperty("status").GetString() == "Healthy" && databases.GetArrayLength() == 4, "availability");
    foreach (var file in databases.EnumerateArray())
        Require(file.GetProperty("sizeBytes").GetInt64() > 1_000_000, "expected full-size data");
    foreach (var ip in new[] { "8.8.8.8", "223.5.5.5", "2400:3200::1", "2606:4700:4700::1111" })
    foreach (var lang in new[] { "en", "zh-CN", "original" })
    {
        var path = $"/ip/{ip}?lang={lang}";
        var standard = await http.GetFromJsonAsync<JsonElement>(path);
        var detailed = await http.GetFromJsonAsync<JsonElement>(path + "&details=true");
        Require(standard.EnumerateObject().Count() == 16 && detailed.EnumerateObject().Count() == 20, "shape");
        Require(standard.GetProperty("ip").GetString() == ip && standard.GetProperty("found").GetBoolean(), "hit");
        Require(standard.GetProperty("city").ValueKind == JsonValueKind.String &&
            standard.GetProperty("asn").ValueKind == JsonValueKind.Number, "city and ASN");
        foreach (var field in standard.EnumerateObject())
            Require(field.Value.GetRawText() == detailed.GetProperty(field.Name).GetRawText(), field.Name);
        var sources = detailed.GetProperty("sources");
        Require(sources.GetArrayLength() == 3 && sources.EnumerateArray().All(s =>
            s.GetProperty("status").GetString() is "found" or "notFound"), "source status");
        Console.WriteLine($"{ip} {lang} {standard.GetProperty("city")} AS{standard.GetProperty("asn")}");
    }
    return 0;
}

if (args is not [var mode, var duration, var workers] || mode is not ("matrix" or "mixed"))
    throw new ArgumentException("Use check, watch SECONDS, mirror DIR or matrix|mixed SECONDS WORKERS");

int seconds = int.Parse(duration), clients = int.Parse(workers);
Require(seconds > 0 && clients > 0, "positive duration and concurrency");
var random = new Random(12345);
int[] ipv4 = [8, 23, 52, 104, 151, 180, 202, 223];
string[] ipv6 = ["2001:4860", "2400:3200", "2606:4700", "2a00:1450"];
string[] targets = Enumerable.Range(0, 16384).Select(i => i % 2 == 0
    ? $"{ipv4[random.Next(ipv4.Length)]}.{random.Next(256)}.{random.Next(256)}.{random.Next(256)}"
    : $"{ipv6[random.Next(ipv6.Length)]}:{random.Next(65536):x}::{random.Next(1,65536):x}").ToArray();

string PathFor(int i, bool repeated, bool detail, bool chinese, int family)
{
    var v4 = family == 4 || family == 0 && i % 2 == 0;
    var target = repeated ? (v4 ? "8.8.8.8" : "2400:3200::1") : targets[i / 2 * 2 + (v4 ? 0 : 1)];
    return $"/ip/{target}?lang={(chinese ? "zh-CN" : "en")}&details={detail}";
}

async Task<int> Run(string label, int period, Func<int,string> path)
{
    var paths = Enumerable.Range(0, targets.Length).Select(path).ToArray();
    var started = DateTime.UtcNow;
    var clock = Stopwatch.StartNew();
    var samples = await Task.WhenAll(Enumerable.Range(0, clients).Select(async id =>
    {
        // 10 microsecond buckets, last bucket represents >= 1 second.
        var bins = new long[100001];
        int errors = 0, count = 0;
        while (clock.Elapsed.TotalSeconds < period)
        {
            var url = paths[(id * 7919 + count++) % paths.Length];
            var start = Stopwatch.GetTimestamp();
            try
            {
                using var response = await http.GetAsync(url);
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength is 0) errors++;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { errors++; }
            var ticks = Stopwatch.GetElapsedTime(start).Ticks;
            bins[Math.Min(100000, (ticks + 99) / 100)]++;
        }
        return (bins, errors, count);
    }));
    var elapsed = clock.Elapsed.TotalSeconds;
    var total = samples.Sum(s => s.count);
    var failures = samples.Sum(s => s.errors);
    double Percentile(double quantile)
    {
        long n = 0;
        for (int i = 0; i <= 100000; i++)
        {
            foreach (var sample in samples) n += sample.bins[i];
            if (n >= total * quantile) return i / 100d;
        }
        throw new InvalidOperationException();
    }
    Console.WriteLine(FormattableString.Invariant($"{started:O} {label} {elapsed:F3} {total} {failures} {(total-failures)/elapsed:F0} {Percentile(.50):F2} {Percentile(.95):F2} {Percentile(.99):F2}"));
    return failures;
}

string Mixed(int i) => PathFor(i, false, (i & 2) != 0, (i & 4) != 0, 0);
Console.WriteLine("UTC workload seconds requests errors successful/s p50ms p95ms p99ms");
var errors = await Run("warmup", 10, Mixed);
if (mode == "matrix")
{
    foreach (var detail in new[] { false, true })
    foreach (var chinese in new[] { false, true })
    foreach (var family in new[] { 4, 6 })
    foreach (var repeated in new[] { false, true })
    {
        var name = $"v{family}-{(repeated ? "repeat" : "random")}-{(detail ? "detail" : "standard")}-{(chinese ? "zh" : "en")}";
        errors += await Run(name, seconds, i => PathFor(i, repeated, detail, chinese, family));
    }
}
else
{
    for (var remaining = seconds; remaining > 0; remaining -= 30)
        errors += await Run("mixed", Math.Min(30, remaining), Mixed);
}
return errors > 0 ? 1 : 0;

static void Require(bool condition, string check)
{
    if (!condition) throw new InvalidDataException($"Validation failed: {check}");
}

// Optional DOTNET_STARTUP_HOOKS sampler in the isolated API container only.
public class StartupHook
{
    private static Timer? _timer;
    public static void Initialize()
    {
        if (Environment.GetCommandLineArgs().Length != 1) return;
        _timer = new Timer(_ =>
        {
            var status = File.ReadLines("/proc/self/status").Where(l => l.StartsWith("VmRSS:") || l.StartsWith("RssFile:"))
                .Select(l => long.Parse(l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[1]) * 1024).ToArray();
            var memory = File.ReadAllText("/sys/fs/cgroup/memory.current").Trim();
            var peak = File.ReadAllText("/sys/fs/cgroup/memory.peak").Trim();
            Console.WriteLine($"{DateTime.UtcNow:O} sample {memory} {peak} {status[0]} {status[1]} {GC.GetTotalMemory(false)} {GC.GetTotalAllocatedBytes()}");
        }, null, 0, 1000);
    }
}
