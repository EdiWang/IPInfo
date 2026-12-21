using IPInfo.Providers;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IPInfo.DatabaseManagement;

internal sealed partial class DatabaseDownloader(IHttpClientFactory clients, TimeProvider time)
{
    internal const string ClientName = "database-downloads";
    private const string Releases = "https://api.github.com/repos/metowolf/qqwry.dat/releases/latest";

    public async Task<UpdateResult> AcquireAsync(UpdateTarget target, bool force, CancellationToken token)
    {
        using var client = clients.CreateClient(ClientName);
        var now = time.GetUtcNow();
        var previous = target.Current;
        if (target.Monthly && !force && string.CompareOrdinal(previous?.Version, Month(now)) >= 0)
            return UpdateResult.Unchanged;

        if (target.Provider == ProviderIds.Qqwry && target.File.DownloadUrl is null)
            return await FetchReleaseAsync(client, target, force, token);

        try
        {
            return await FetchAsync(client, target, Url(target, now), target.Monthly ? Month(now) : null,
                null, force, token);
        }
        catch (RemoteFailure ex) when (target.Monthly && ex.Status == 404 && !ex.Metadata && !force &&
            Url(target, now) != Url(target, now.AddMonths(-1)))
        {
            if (previous is not null) return UpdateResult.Unchanged;
            var last = now.AddMonths(-1);
            return await FetchAsync(client, target, Url(target, last), Month(last), null, false, token);
        }
    }

    private async Task<UpdateResult> FetchReleaseAsync(HttpClient client, UpdateTarget target, bool force,
        CancellationToken token)
    {
        using var release = await GetAsync(client, Releases, null, token, metadata: true);
        using var doc = JsonDocument.Parse(await DownloadContent.MetadataAsync(release.Content, token));
        var tag = doc.RootElement.GetProperty("tag_name").GetString();
        if (!DateOnly.TryParseExact(tag, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new InvalidDataException("Unexpected QQWry release tag.");
        if (!force && target.Current?.Version == tag) return UpdateResult.Unchanged;
        if (string.CompareOrdinal(target.Current?.Version, tag) > 0) throw new InvalidDataException("Older release.");
        var asset = doc.RootElement.GetProperty("assets").EnumerateArray()
            .Single(a => a.GetProperty("name").GetString() == "qqwry.dat");
        var digest = asset.TryGetProperty("digest", out var property) ? property.GetString() : null;
        var url = $"https://github.com/metowolf/qqwry.dat/releases/download/{tag}/qqwry.dat";
        return await FetchAsync(client, target, url, tag, digest, force, token);
    }

    private static string Month(DateTimeOffset date) => date.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private static string Url(UpdateTarget target, DateTimeOffset date)
    {
        if (target.File.DownloadUrl is { } custom)
            return custom.Replace("{yyyy-MM}", Month(date), StringComparison.Ordinal)
                .Replace("{yyyy}", date.ToString("yyyy", CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("{MM}", date.ToString("MM", CultureInfo.InvariantCulture), StringComparison.Ordinal);

        if (target.Monthly) return $"https://download.db-ip.com/free/{target.Provider}-{Month(date)}.mmdb.gz";
        var family = target.File.Family == AddressFamily.InterNetwork ? 4 : 6;
        return $"https://raw.githubusercontent.com/lionsoul2014/ip2region/master/data/ip2region_v{family}.xdb";
    }

    private async Task<UpdateResult> FetchAsync(HttpClient client, UpdateTarget target, string url,
        string? version, string? digest, bool force, CancellationToken token)
    {
        var previous = target.Current;
        var conditional = !force && version == previous?.Version ? previous : null;
        using var response = await GetAsync(client, url, conditional, token);
        if (response.StatusCode == HttpStatusCode.NotModified) return UpdateResult.Unchanged;

        var destination = target.Destination;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await DownloadContent.SaveAsync(response.Content, temp, target.Monthly, token);
            var sha1 = target.Monthly && target.File.DownloadUrl is null
                ? await PublisherChecksumAsync(client, target.Provider, url, token) : null;
            var hash = await DownloadContent.HashAsync(temp, sha1, token);
            if (digest is not null && !digest.Equals("sha256:" + hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Asset checksum mismatch.");

            var tag = response.Headers.ETag?.ToString();
            var modified = response.Content.Headers.LastModified;
            if (hash == previous?.Sha256)
            {
                target.Current = previous with { ETag = tag, Modified = modified, Version = version };
                return UpdateResult.Unchanged;
            }

            var build = DownloadContent.Validate(target, temp);
            if (build < previous?.Build || target.Monthly && string.CompareOrdinal(version, previous?.Version) < 0)
                throw new InvalidDataException("Refusing an older database.");

            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite: true);
            target.Current = new(destination, hash, version, tag, modified, build);
            return UpdateResult.Downloaded;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, DownloadState? previous,
        CancellationToken token, bool metadata = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (previous?.ETag is { } tag) request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(tag));
        else if (previous?.Modified is { } modified) request.Headers.IfModifiedSince = modified;
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.OK ||
            response.StatusCode == HttpStatusCode.NotModified &&
            (request.Headers.IfNoneMatch.Count > 0 || request.Headers.IfModifiedSince.HasValue))
            return response;

        using (response)
        {
            var retry = response.Headers.RetryAfter;
            throw new RemoteFailure((int)response.StatusCode, retry?.Delta ?? retry?.Date - time.GetUtcNow(), metadata);
        }
    }

    // Match the MMDB link and its own checksum, never the adjacent CSV digest.
    [GeneratedRegex(@"SHA1SUM\s*</dt>\s*<dd[^>]*>\s*([0-9a-f]{40})\s*</dd>", RegexOptions.IgnoreCase)]
    private static partial Regex Sha1Field();

    private async Task<string?> PublisherChecksumAsync(HttpClient client, string provider, string url, CancellationToken token)
    {
        var product = provider == ProviderIds.City ? "city" : "asn";
        using var response = await GetAsync(client, $"https://db-ip.com/db/download/ip-to-{product}-lite",
            null, token, metadata: true);
        var html = Encoding.UTF8.GetString(await DownloadContent.MetadataAsync(response.Content, token));
        var link = html.IndexOf(url, StringComparison.Ordinal);
        // The publisher lists only its latest month. Older releases may lack a checksum.
        var latest = $"https://download.db-ip.com/free/{provider}-{Month(time.GetUtcNow())}.mmdb.gz";
        if (link < 0 && url != latest && html.Contains(latest, StringComparison.Ordinal)) return null;
        if (link < 0) throw new InvalidDataException("Missing MMDB link.");
        var start = html.LastIndexOf("</a>", link, StringComparison.OrdinalIgnoreCase);
        var match = Sha1Field().Matches(html[Math.Max(0, start)..link]).LastOrDefault();
        return match?.Groups[1].Value ?? throw new InvalidDataException("Missing MMDB checksum.");
    }
}
