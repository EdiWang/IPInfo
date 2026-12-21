using IPInfo.Configuration;
using IPInfo.DatabaseManagement;
using IPInfo.Providers;
using IPInfo.Services;
using Microsoft.Extensions.Options;

namespace IPInfo.Commands;

internal sealed record CommandRequest(bool Status, string? Provider = null, bool Force = false)
{
    public const string Usage = "Usage: dotnet IPInfo.dll status | update [--provider <id>] [--force] | healthcheck";

    public static bool IsCommand(string[] args) => args is [var first, ..] &&
        (first is "--force" or "--provider" or "--help" ||
         !first.StartsWith('-') && !first.StartsWith('/') && !first.Contains('='));

    public static CommandRequest? Parse(string[] args)
    {
        if (args is ["status"]) return new(true);
        if (args is not ["update", ..]) return null;

        string? provider = null;
        var force = false;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--force" && !force) force = true;
            else if (args[i] == "--provider" && provider is null && ++i < args.Length &&
                args[i] is ProviderIds.City or ProviderIds.Asn or ProviderIds.Ip2Region or ProviderIds.Qqwry)
                provider = args[i];
            else return null;
        }
        return new(false, provider, force);
    }
}

internal sealed record FileResult(string Provider, string Key, bool Managed, bool Automatic,
    bool Available, string? Result, string? Version, string? Sha256, string? PreviousFile,
    DateTimeOffset? PublishedUtc, DateTimeOffset? InstalledUtc, DateTimeOffset? LastCheckUtc,
    DateTimeOffset? LastSuccessfulCheckUtc, DateTimeOffset? LastUpdateUtc, int ConsecutiveFailures,
    bool RepairNeeded, bool Updating);

internal sealed record CommandReply(int ExitCode, string? Error = null,
    bool? DownloadsEnabled = null, FileResult[]? Databases = null);

internal sealed class DatabaseCommands(ProviderCatalog catalog, IpDatabaseProviderCollection readers,
    DatabaseUpdates updates, IOptions<IpInfoOptions> options)
{
    private readonly UpdateOptions _settings = options.Value.DatabaseUpdate;

    public async Task<CommandReply> ExecuteAsync(string[] args, CancellationToken token)
    {
        var request = CommandRequest.Parse(args);
        if (request is null) return new(2, CommandRequest.Usage);
        var files = catalog.Enabled.Where(p => request.Provider is null || p.Id == request.Provider)
            .SelectMany(p => p.Files.Select(f => (Provider: p, File: f))).ToArray();
        if (!request.Status)
        {
            if (files.Length == 0) return new(1, "No matching enabled provider.");
            if (!_settings.Enabled) return new(1, "Database downloads are disabled.");
            if (files.All(f => !f.File.IsManaged)) return new(1, "All selected files have fixed paths.");
        }

        var results = await Task.WhenAll(files.Select(async item =>
        {
            var (provider, file) = item;
            var key = UpdateTarget.FileKey(provider.Id, file);
            string? result = null;
            if (!request.Status)
            {
                result = file.IsManaged
                    ? (await updates.RunAsync(key, automatic: false, request.Force, token)).Result.ToString()
                    : "SkippedFixed";
            }
            var database = readers.Storage[file];
            var meta = database.Metadata;
            return new FileResult(provider.Id, key, file.IsManaged,
                file.IsManaged && provider.AutoUpdate && _settings.Enabled && _settings.Automatic,
                database.IsAvailable, result, meta.Version, meta.Sha256, meta.PreviousFile,
                meta.PublishedUtc, meta.InstalledUtc, meta.LastCheckUtc, meta.LastSuccessfulCheckUtc,
                meta.LastUpdateUtc, meta.ConsecutiveFailures, meta.RepairNeeded, updates.IsRunning(key));
        }));
        var failed = results.Any(r => r.Result is "Failed" or "Denied" or "Busy");
        return new(failed ? 1 : 0, failed ? "One or more updates did not complete." : null,
            _settings.Enabled, results);
    }
}
