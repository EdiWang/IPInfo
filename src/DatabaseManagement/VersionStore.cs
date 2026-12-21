using IPInfo.Providers;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IPInfo.DatabaseManagement;

internal sealed record DatabaseMetadata
{
    public string? Provider { get; init; }
    public string? Version { get; init; }
    public string? CurrentFile { get; init; }
    public string? PreviousFile { get; init; }
    public long SizeBytes { get; init; }
    public string? Sha256 { get; init; }
    public DateTimeOffset? PublishedUtc { get; init; }
    public DateTimeOffset? InstalledUtc { get; init; }
    public DateTimeOffset? LastCheckUtc { get; init; }
    public DateTimeOffset? LastSuccessfulCheckUtc { get; init; }
    public DateTimeOffset? LastUpdateUtc { get; init; }
    public string? ETag { get; init; }
    public DateTimeOffset? LastModified { get; init; }
    public int ConsecutiveFailures { get; init; }
    public bool RepairNeeded { get; init; }
}

// One directory and one atomic pointer per physical file. Only names in our
// reserved namespace may be discovered without a pointer or garbage collected.
internal sealed partial class VersionStore(string provider, DatabaseFile file, string extension, ILogger logger)
{
    private string Pointer => Path.Combine(file.Directory, "metadata.json");

    [GeneratedRegex(@"^ipinfo-(?<ticks>[0-9]{19})-(?<version>[0-9]{4}-[0-9]{2}|[0-9]{8}|local)-(?<hash>[a-f0-9]{64})$")]
    private static partial Regex OwnedName();

    private Match MatchName(string name) => OwnedName().Match(Path.GetFileNameWithoutExtension(name));

    public DatabaseMetadata Load()
    {
        if (File.Exists(Pointer))
        {
            try
            {
                using var stream = File.OpenRead(Pointer);
                var data = JsonSerializer.Deserialize<DatabaseMetadata>(stream, JsonSerializerOptions.Web);
                if (data is not null && (data.Provider is null || data.Provider == provider) &&
                    data.ConsecutiveFailures is >= 0 and < int.MaxValue)
                    return data with { Provider = provider };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                logger.LogWarning("Cannot read {Provider} metadata ({Error}). Recovering from disk.", provider, ex.GetType().Name);
            }
        }
        return new() { Provider = provider };
    }

    public string[] Versions()
    {
        if (!Directory.Exists(file.Directory)) return [];
        return Directory.EnumerateFiles(file.Directory, "ipinfo-*" + extension)
            .Select(path => Path.GetFileName(path))
            .Where(name => MatchName(name).Success)
            .OrderDescending(StringComparer.Ordinal).ToArray();
    }

    public bool IsNewer(string name, string current) =>
        MatchName(name).Success && MatchName(current).Success && string.CompareOrdinal(name, current) > 0;

    public DownloadState Inspect(string name, DatabaseMetadata metadata, bool validatePrevious)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            !name.EndsWith(extension, StringComparison.Ordinal))
            throw new InvalidDataException();

        var path = Path.Combine(file.Directory, name);
        if (new FileInfo(path).LinkTarget is not null) throw new InvalidDataException();
        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        var match = MatchName(name);
        var current = metadata.CurrentFile == name;
        if (match.Success ? match.Groups["hash"].Value != hash :
            current && metadata.Sha256 is not null && metadata.Sha256 != hash)
            throw new InvalidDataException("Database checksum mismatch.");

        var label = match.Success ? match.Groups["version"].Value : Path.GetFileNameWithoutExtension(name);
        var monthly = provider is ProviderIds.City or ProviderIds.Asn;
        var format = monthly ? "yyyy-MM" : "yyyyMMdd";
        var version = provider != ProviderIds.Ip2Region &&
            DateTime.TryParseExact(label, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ? label : null;
        if (current && metadata.Version is { } saved && provider != ProviderIds.Ip2Region &&
            DateTime.TryParseExact(saved, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            version = saved;

        var tag = current && EntityTagHeaderValue.TryParse(metadata.ETag, out var parsed) ? parsed.ToString() : null;
        return new(path, hash, version, tag,
            current ? metadata.LastModified : null, validatePrevious ? DownloadContent.Validate(provider, file, path) : 0);
    }

    public DownloadState PublishFile(DownloadState candidate, DateTimeOffset now)
    {
        var ticks = now.UtcTicks;
        var latest = Versions().FirstOrDefault();
        if (latest is not null && long.TryParse(MatchName(latest).Groups["ticks"].Value, out var previous))
            ticks = Math.Max(ticks, previous + 1);
        var name = FormattableString.Invariant($"ipinfo-{ticks:D19}-{candidate.Version ?? "local"}-{candidate.Sha256}{extension}");
        var path = Path.Combine(file.Directory, name);
        File.Move(candidate.Path, path);
        return candidate with { Path = path };
    }

    public DatabaseMetadata Describe(DownloadState state, string? previous, DateTimeOffset? installed)
    {
        var name = Path.GetFileName(state.Path);
        var match = MatchName(name);
        if (installed is null && match.Success && long.TryParse(match.Groups["ticks"].Value, out var ticks)
            && ticks <= DateTime.MaxValue.Ticks)
            installed = new DateTimeOffset(ticks, TimeSpan.Zero);
        return new()
        {
            Provider = provider, CurrentFile = name, PreviousFile = previous,
            Version = state.Version ?? state.Sha256[..12], Sha256 = state.Sha256,
            SizeBytes = new FileInfo(state.Path).Length, ETag = state.ETag, LastModified = state.Modified,
            PublishedUtc = Publication(provider, state.Build, state.Version),
            InstalledUtc = installed, LastUpdateUtc = installed
        };
    }

    internal static DateTimeOffset? Publication(string provider, long build, string? version) => provider switch
    {
        ProviderIds.City or ProviderIds.Asn when build > DateTime.UnixEpoch.Ticks => new(build, TimeSpan.Zero),
        ProviderIds.Ip2Region when build > 0 => DateTimeOffset.FromUnixTimeSeconds(build),
        ProviderIds.Qqwry when version is not null => DateTimeOffset.ParseExact(version, "yyyyMMdd",
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
        _ => null
    };

    public static string TemporaryPath(DatabaseFile file) =>
        Path.Combine(file.Directory, $"ipinfo-{Guid.NewGuid():N}.tmp");

    public void Save(DatabaseMetadata metadata)
    {
        Directory.CreateDirectory(file.Directory);
        var temp = TemporaryPath(file);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, metadata, JsonSerializerOptions.Web);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, Pointer, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    public void Maintain(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not maintain {Provider} storage ({Error}).", provider, ex.GetType().Name);
        }
    }

    public void CleanInterruptedWrites()
    {
        if (!Directory.Exists(file.Directory)) return;
        foreach (var path in Directory.EnumerateFiles(file.Directory, "ipinfo-*.tmp"))
        {
            var stem = Path.GetFileNameWithoutExtension(path);
            if (Guid.TryParseExact(stem["ipinfo-".Length..], "N", out _)) File.Delete(path);
        }
    }

    public void Prune(DatabaseMetadata metadata)
    {
        foreach (var name in Versions())
            if (name != metadata.CurrentFile && name != metadata.PreviousFile)
                File.Delete(Path.Combine(file.Directory, name));
    }
}
