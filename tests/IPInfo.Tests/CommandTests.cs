using IPInfo.Commands;
using IPInfo.Configuration;
using IPInfo.DatabaseManagement;
using IPInfo.Providers;
using IPInfo.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Text.Json;
using Xunit;

namespace IPInfo.Tests;

public sealed class CommandTests : IAsyncLifetime
{
    private readonly ReaderFixtures _files = new();
    private readonly FakeHttp _http = new();
    private readonly IpInfoOptions _options = new();
    private readonly string _instance = Guid.NewGuid().ToString("N");
    private CommandPipe Pipe => new(_instance);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private IpDatabaseProviderCollection? _readers;
    private CommandServer? _server;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    private async Task<DatabaseUpdates> Start()
    {
        _options.IpDatabases.DataDirectory = _files.Root;
        var catalog = new ProviderCatalog(_options.IpDatabases);
        var settings = Options.Create(_options);
        _readers = new(catalog, NullLoggerFactory.Instance, settings);
        var updates = new DatabaseUpdates(catalog, settings, _readers, new(_http, TimeProvider.System),
            TimeProvider.System, NullLogger<DatabaseUpdates>.Instance);
        _server = new(Pipe, new(catalog, _readers, updates, settings), NullLogger<CommandServer>.Instance);
        await _server.StartAsync(Token);
        return updates;
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
        {
            await _server.StopAsync(CancellationToken.None);
            _server.Dispose();
        }
        _readers?.Dispose();
        _http.Dispose();
        _files.Dispose();
    }

    private Task<CommandReply> Run(params string[] args) => CommandClient.SendAsync(Pipe, args, Token);

    [Theory]
    [InlineData("status --force")]
    [InlineData("update --force --force")]
    [InlineData("update --provider")]
    [InlineData("update --provider unknown")]
    [InlineData("update --provider qqwry --provider ip2region")]
    [InlineData("anything")]
    public async Task InvalidCommands_RejectBeforeConnecting(string command)
    {
        Assert.Equal(2, (await Run(command.Split(' '))).ExitCode);
        Assert.Empty(Directory.GetFileSystemEntries(_files.Root));
    }

    [Fact]
    public async Task CliProcess_ContactsExistingHostAndReturnsMachineReadableOutput()
    {
        _options.DatabaseUpdate.Enabled = false;
        await Start();
        async Task<(int Code, string Output, string Error)> Invoke(params string[] args)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment["IPINFO_INSTANCE"] = _instance;
            start.Environment["DatabaseUpdate__Enabled"] = "true";
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync(Token);
            var stderr = process.StandardError.ReadToEndAsync(Token);
            await process.WaitForExitAsync(Token).WaitAsync(TimeSpan.FromSeconds(15), Token);
            return (process.ExitCode, await stdout, await stderr);
        }

        var status = await Invoke("status");
        Assert.Equal(0, status.Code);
        Assert.Empty(status.Error);
        using var json = JsonDocument.Parse(status.Output);
        Assert.False(json.RootElement.GetProperty("downloadsEnabled").GetBoolean());
        var update = await Invoke("update", "--force");
        Assert.Equal(1, update.Code);
        Assert.Empty(update.Output);
        Assert.Contains("disabled", update.Error);
        Assert.Equal(2, (await Invoke("update", "--bad")).Code);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task MissingServer_NoFallbackWriter()
    {
        var reply = await CommandClient.SendAsync(Pipe, ["update", "--force"], Token, 100);
        Assert.Equal(3, reply.ExitCode);
        Assert.Empty(Directory.GetFileSystemEntries(_files.Root));
    }

    [Fact]
    public async Task Offline_StatusWorksButForceCannotOverridePolicy()
    {
        _options.DatabaseUpdate.Enabled = false;
        _options.IpDatabases.Providers.DbIpCityLite.Path = _files.Write("private.mmdb", ReaderFixtures.City());
        await Start();
        var reply = await Run("status");
        Assert.Equal(0, reply.ExitCode);
        Assert.False(reply.DownloadsEnabled);
        Assert.Equal(4, reply.Databases!.Length);
        Assert.True(Assert.Single(reply.Databases, f => !f.Managed).Available);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(reply));
        Assert.Equal(1, (await Run("update", "--force")).ExitCode);
        Assert.Empty(_http.Requests);
        Assert.Single(Directory.GetFileSystemEntries(_files.Root));
    }

    [Fact]
    public async Task TargetedUpdate_UsesBothFamiliesAndForceBypassesValidators()
    {
        _options.DatabaseUpdate.Automatic = false;
        var xdb = _options.IpDatabases.Providers.Ip2Region;
        xdb.AutoUpdate = false;
        xdb.IPv4DownloadUrl = "https://private.invalid/v4.xdb?secret=abc";
        _options.IpDatabases.Providers.DbIpCityLite.Path = _files.Write("operator.mmdb", ReaderFixtures.City());
        await Start();
        var conditionals = 0;
        _http.Respond = (request, _) =>
        {
            if (request.Headers.IfNoneMatch.Count > 0) Interlocked.Increment(ref conditionals);
            var family = request.RequestUri!.AbsolutePath.EndsWith("v4.xdb") ? 4 : 6;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(ReaderFixtures.Xdb(family, "Japan|0|Tokyo|0|JP"))
            };
            response.Headers.ETag = new("\"v1\"");
            return Task.FromResult(response);
        };
        Assert.Equal(1, (await Run("update", "--provider", "qqwry")).ExitCode);
        Assert.Equal(1, (await Run("update", "--provider", ProviderIds.City)).ExitCode);
        var reply = await Run("update", "--provider", "ip2region");
        Assert.Equal(0, reply.ExitCode);
        Assert.Equal(2, reply.Databases!.Length);
        Assert.All(reply.Databases, f =>
        {
            Assert.True(f.Available);
            Assert.False(f.Automatic);
            Assert.Equal("Downloaded", f.Result);
            Assert.Equal(64, f.Sha256!.Length);
        });
        Assert.DoesNotContain("private", JsonSerializer.Serialize(await Run("status")));
        Assert.Equal(0, (await Run("update", "--provider", "ip2region")).ExitCode);
        Assert.Equal(0, (await Run("update", "--force", "--provider", "ip2region")).ExitCode);
        Assert.Equal(6, _http.Requests.Count);
        Assert.Equal(2, conditionals);
    }

    [Fact]
    public async Task AllFiles_ReportsPartialFailureAndSkipsFixedFiles()
    {
        _options.IpDatabases.Providers.Ip2Region.IPv4Path =
            _files.Write("fixed.xdb", ReaderFixtures.Xdb(4, "China|0|0|0|CN"));
        await Start();
        var reply = await Run("update");
        Assert.Equal(1, reply.ExitCode);
        Assert.Equal(3, _http.Requests.Count);
        Assert.Single(reply.Databases!, f => f.Result == "SkippedFixed");
        Assert.All(reply.Databases!.Where(f => f.Managed), f => Assert.Equal(1, f.ConsecutiveFailures));
    }

    [Fact]
    public async Task ConcurrentCommands_ShareSchedulerGateAndDisconnectCancelsDownload()
    {
        var updates = await Start();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.Respond = async (_, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage();
        };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var pending = CommandClient.SendAsync(Pipe, ["update", "--provider", ProviderIds.City], cancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(UpdateResult.Busy, (await updates.RunAsync(ProviderIds.City, true, false, Token)).Result);
        var other = await Run("update", "--provider", ProviderIds.City, "--force");
        Assert.Equal(1, other.ExitCode);
        Assert.Equal("Busy", Assert.Single(other.Databases!).Result);
        Assert.Single((await Run("status")).Databases!, f => f.Updating);
        await cancel.CancelAsync();
        Assert.Equal(130, (await pending).ExitCode);
        Assert.True(SpinWait.SpinUntil(() => !updates.IsRunning(ProviderIds.City), TimeSpan.FromSeconds(5)));
        Assert.Single(_http.Requests);
        Assert.Equal(0, (await Run("status")).ExitCode);
    }

    [Fact]
    public async Task ServerShutdown_CancelsActiveAndQueuedUpdates()
    {
        _options.DatabaseUpdate.MaxConcurrentUpdates = 1;
        var updates = await Start();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _http.Respond = async (_, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage();
        };

        var pending = Run("update");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        await _server!.StopAsync(Token).WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal(3, (await pending).ExitCode);
        Assert.Single(_http.Requests);
        Assert.DoesNotContain(updates.AutomaticKeys, updates.IsRunning);
        Assert.Empty(Directory.GetFileSystemEntries(_files.Root));
    }

    [Fact]
    public async Task MalformedRequests_DoNotPreventLaterConnections()
    {
        await Start();
        for (var i = 0; i < 6; i++)
        {
            using var pipe = new NamedPipeClientStream(".", Pipe.Name, PipeDirection.InOut, CommandPipe.Options);
            await pipe.ConnectAsync(3000, Token);
            await pipe.WriteAsync(new byte[] { 255, 255, 255, 127 }, Token);
        }
        for (var i = 0; i < 8; i++)
            Assert.Equal(0, (await Run("status")).ExitCode);
        Assert.Empty(_http.Requests);
    }
}
