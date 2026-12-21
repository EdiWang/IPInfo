# IPInfo

IPInfo is an ASP.NET Core Minimal API for offline IP geolocation.

The 3.0 development branch reads local DB-IP City Lite, DB-IP ASN Lite and
ip2region files for IPv4 and IPv6. Optional QQWry supports IPv4. Standard lookups return one
merged location with independent ISP, ASN and organization fields. See the
[implementation plan](PLAN.md) for batch status.
Forwarded addresses are ignored until trusted proxies are configured.
See the [3.0 release notes](RELEASE_NOTES.md) for breaking changes and
[database licenses](DATA-LICENSES.md) for source terms and attribution.

## Features

- Detect the caller's IPv4 or IPv6 address
- Look up geolocation (country, region, city, ISP) for the caller or a specified IPv4 or IPv6 address
- Supports reverse proxy environments via `X-Forwarded-For` header
- Built-in rate limiting (per-IP and global)
- Returns structured JSON responses with [RFC 7807](https://datatracker.ietf.org/doc/html/rfc7807) Problem Details on errors
- Activates managed downloads immediately. Restart after replacing a fixed file
- Liveness and database readiness health checks
- Docker-ready

## Architecture

The Minimal API validates and normalizes addresses before calling the lookup
resolver. Providers read local MMDB, XDB or QQWry files. The resolver selects
geographic fields and independent network data, then the offline localizer
renders display names. Detailed responses retain the original source records.

The database updater validates managed files before activating a new reader.
Existing lookups finish on the previous reader. Fixed paths are opened at
startup and require a restart after replacement. Health checks and the local
CLI report the running service's database state.

## API Endpoints

| Method | Path            | Description                          |
|--------|-----------------|--------------------------------------|
| GET    | `/`             | Detect the caller's IP and look up geolocation |
| GET    | `/ip`           | Detect the caller's IP and look up geolocation |
| GET    | `/ip/{ip}`      | Look up an IPv4 or IPv6 address      |
| GET    | `/ip/plain`     | Return the normalized caller IP as plain text |
| GET    | `/openapi/v3.json` | Download the OpenAPI 3.1 document |
| GET    | `/db-info`      | Return public database file metadata |
| GET    | `/health/live`  | Process liveness check               |
| GET    | `/health/ready` | Database readiness check             |

### Lookup options

Use the same options on `/`, `/ip` and `/ip/{ip}`. Specify each option once.

| Parameter | Behavior |
|---|---|
| `lang` | `en`, `zh-CN` or `original`. An explicit option overrides Accept-Language and the configured default. |
| `provider` | Restrict the entire lookup to one enabled ID, `dbip-city-lite`, `dbip-asn-lite`, `ip2region` or `qqwry`. |
| `details` | `true` adds `language`, `fieldLanguages`, `fieldSources` and `sources`. Defaults to `false`. |

```bash
curl http://localhost:5163/ip/plain
curl 'http://localhost:5163/ip/223.5.5.5?lang=en&provider=ip2region&details=true'
curl -H 'Accept-Language: zh-CN, en;q=0.8' http://localhost:5163/ip/2606:4700:4700::1111
```

The standard response always contains 16 fields. This illustrative response
uses `GET /ip/223.5.5.5?lang=en&provider=ip2region`.

```json
{
  "ip": "223.5.5.5",
  "ipVersion": 4,
  "ipType": "public",
  "found": true,
  "continentCode": null,
  "continent": null,
  "countryCode": "CN",
  "country": "China",
  "regionCode": "CN-ZJ",
  "region": "Zhejiang",
  "city": "Hangzhou",
  "latitude": null,
  "longitude": null,
  "isp": "阿里",
  "asn": null,
  "organization": null
}
```

`found` reflects geographic identity. An ASN-only result can contain a numeric
ASN and organization with `found=false`. Special addresses such as `::1` return
200 with null data fields, even without usable files. Coordinates are approximate.

The negotiated language appears in `Content-Language`. When the request header
can affect the response, the server sends `Vary: Accept-Language`. The explicit
`original` mode preserves each source spelling and omits Content-Language.
Detailed source records retain original names regardless of language. Status
values are `found`, `notFound`, `unsupported`, `unavailable` and `error`.
QQWry free-form location text appears as `unstructuredLocation` in its source.

[City Lite](https://db-ip.com/db/download/ip-to-city-lite) and
[ASN Lite](https://db-ip.com/db/download/ip-to-asn-lite) data by
[DB-IP](https://db-ip.com/) are licensed under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
Credit DB-IP and link to DB-IP.com on web pages displaying or using their results.
IPInfo can combine and localize data. See the [offline name index notices](src/Localization/Data/NOTICE.txt).

### `/db-info` Response

The public database report returns HTTP 200 even when no database is
available. Its status follows readiness. Each enabled file gets an entry.
ip2region has separate IPv4 and IPv6 entries. The example shows a single
fixed QQWry file.

```json
{
  "status": "Healthy",
  "databases": [
    {
      "provider": "qqwry",
      "type": "dat",
      "ipVersions": [4],
      "available": true,
      "version": null,
      "sizeBytes": 10926162,
      "automatic": false,
      "stale": null,
      "publishedUtc": null,
      "installedUtc": null,
      "lastCheckUtc": null,
      "lastSuccessfulCheckUtc": null,
      "lastUpdateUtc": null,
      "source": "https://github.com/metowolf/qqwry.dat",
      "license": null,
      "attribution": "QQWry"
    }
  ]
}
```

Unknown values are null. Source links point to public projects. Paths,
filenames, private mirrors and credentials are excluded. An unknown data
license requires independent review before use or redistribution.

### Error Response (RFC 7807)

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "Bad Request",
  "status": 400,
  "detail": "Expected an IPv4 or IPv6 address."
}
```

## Rate Limiting

| Limit         | Default |
|---------------|---------|
| Per-IP/second | 10      |
| Global/second | 100     |

When exceeded, the API returns `HTTP 429 Too Many Requests` with `Retry-After` in seconds.

Per-IP limiting and self lookup share one normalized address.
IPv4-mapped IPv6 addresses are normalized to IPv4. Native IPv6 clients
share a quota by /64 by default. Set `RateLimiting:IPv6PrefixLength` to
128 to count individual IPv6 addresses. The prefix only affects the quota.
Lookups, plain text and database metadata consume both limits. Health
probes are exempt. Set `RateLimiting:Enabled=false` to disable both limits.

## Reverse proxies

The default `ForwardedHeaders:Mode` is `Trusted`. With empty trust lists the
API uses the connection peer. Configure the actual proxy peers, for example

```json
{
  "ForwardedHeaders": {
    "Mode": "Trusted",
    "KnownProxies": ["10.0.0.1"],
    "KnownNetworks": ["fd00:1234::/64"],
    "ForwardLimit": 5
  }
}
```

The API reads bare IP literals in `X-Forwarded-For` from right to left,
stopping at the first untrusted address, invalid entry or hop limit.
`Disabled` always uses the peer. `TrustAll` uses the leftmost entry and is
intended only for isolated deployments where a proxy replaces incoming headers.
Use the application settings above to configure forwarding. IPInfo does not
apply the framework's automatic forwarding pass.

## Configuration

| Key | Default | Description |
|-----|---------|-------------|
| `IpDatabases:DataDirectory` | `/data` | Managed database directory |
| `IpDatabases:Providers:DbIpCityLite:Path` | unset | DB-IP City Lite MMDB |
| `IpDatabases:Providers:DbIpAsnLite:Path` | unset | DB-IP ASN Lite MMDB |
| `IpDatabases:Providers:Ip2Region:IPv4Path` | unset | IPv4 XDB v3 |
| `IpDatabases:Providers:Ip2Region:IPv6Path` | unset | IPv6 XDB v3 |
| `IpDatabases:Providers:Qqwry:Enabled` | `false` | Enable the QQWry reader |
| `IpDatabases:Providers:Qqwry:Path` | unset | Operator-managed file, never downloaded over |
| `IpDatabases:Providers:Qqwry:AutoUpdate` | `false` | Allow automatic QQWry downloads |
| `DatabaseUpdate:Enabled` | `true` | Permit database downloads |
| `DatabaseUpdate:Automatic` | `true` | Permit startup and periodic checks |
| `DatabaseUpdate:DefaultIntervalHours` | `24` | Hours between successful checks |
| `DatabaseUpdate:MaxConcurrentUpdates` | `2` | Maximum concurrent file updates |
| `HealthChecks:RequiredProviders` | `[]` | Provider IDs for which every enabled file must be available |
| `HealthChecks:RequiredIpVersions` | `[]` | Required location coverage, 4 and/or 6 |
| `RateLimiting:Enabled` | `true` | Enable fixed windows |
| `RateLimiting:IPv6PrefixLength` | `64` | IPv6 quota prefix from 1 to 128 |
| `RateLimiting:PerIpPerSecond` | `10` | Per-client IP requests per second |
| `RateLimiting:GlobalPerSecond` | `100` | Global requests per second |
| `DatabaseUpdate:StaleWarningDays` | `90` | Warn once per loaded version at this publication age |
| `DatabaseUpdate:MaxAgeDays` | unset | Stop using files at this publication age |

### Database downloads

The .NET background service checks managed files at startup and after the
configured interval. Location data has priority over ASN. Database queries
remain local. To prohibit all network checks and downloads, set
`DatabaseUpdate__Enabled=false`. To stop only startup and periodic checks,
set `DatabaseUpdate__Automatic=false`. Provider `AutoUpdate` switches are
independent. Fixed paths are never download destinations.

DB-IP City Lite and ASN Lite use monthly gzip-compressed MMDB files. The
default sources use the published SHA-1 of the decompressed database when
available. An unpublished UTC month keeps the local file or triggers one
previous-month attempt on cold start. ip2region uses separate raw IPv4 and
IPv6 XDB files. QQWry uses release metadata and the raw DAT asset. Conditional
requests use ETag or Last-Modified when possible. SHA-256 comparisons prevent
rewriting identical files. Failed checks back off independently per file.

Override a single source with `IpDatabases:Providers:<name>:DownloadUrl` or
use `IpDatabases:Providers:Ip2Region:IPv4DownloadUrl` and `IPv6DownloadUrl`.
Use trusted HTTPS mirrors. DB-IP templates support `{yyyy-MM}`, `{yyyy}` and
`{MM}`. A custom mirror must serve the same file format. Custom URLs bypass
the default publisher metadata endpoints. Verify your rights to download
and use each dataset before enabling automatic downloads.

### Versions and recovery

Each managed directory contains immutable versions and a `metadata.json` file.
The directories under the data root are `dbip-city-lite`, `dbip-asn-lite`,
`ip2region/ipv4`, `ip2region/ipv6` and `qqwry`. Give each data root one writer.
Reserve `ipinfo-*` filenames for the application. After validation the updater
opens the new version, replaces the metadata atomically and switches live
queries. Existing lookups finish on the old reader. The previous version
remains available for startup recovery.

At startup the service checks hashes and opens files with the appropriate
reader. If the current file is damaged it loads the previous valid version
and retries the source when automatic updates are permitted. Missing or
unreadable metadata can be rebuilt from validated version files. Back up
the entire directory to preserve check history.

The age policy uses the MMDB or XDB build time or a dated QQWry release.
Unknown publication dates stay usable. Installation time and successful
checks never reset publication age. Fixed paths are read at startup only.
Stop the service before replacing a mapped file or configure a new path
and restart. Never edit an active file in place. To keep an existing
`/data/qqwry.dat`, set `IpDatabases__Providers__Qqwry__Path=/data/qqwry.dat`.
The updater leaves this legacy file untouched.

### Local database commands

Run these commands as the API user inside the running container. For standalone
hosting, use the same OS account and the same published IPInfo.dll as the API.

```sh
docker exec ipinfo dotnet IPInfo.dll status
docker exec ipinfo dotnet IPInfo.dll update
docker exec ipinfo dotnet IPInfo.dll update --provider dbip-city-lite
docker exec ipinfo dotnet IPInfo.dll update --provider ip2region --force
```

Compose enables three providers by default. Their IDs are
`dbip-city-lite`, `dbip-asn-lite` and `ip2region`. Enable optional `qqwry` before targeting it.
Selecting `ip2region` covers both address families.

- `status` reads the running service's state without contacting publishers.
  JSON output includes availability, update activity, version, checksum,
  previous file, UTC timestamps and failure count. A successful status command
  means the service answered. Check each file's `available` value separately.
- `update` checks all enabled managed files or the selected provider.
  Manual checks work with automatic updates disabled. Fixed paths are skipped.
  A selection with only fixed paths fails. A busy file returns `Busy` while
  other files can complete. The API activates successful downloads immediately.
- `--force` bypasses freshness checks. It still respects
  `DatabaseUpdate__Enabled=false`, validation and file ownership.
  Identical content returns `Unchanged`.
- Ctrl+C requests cancellation. Files already published remain active.

The CLI uses a local named pipe restricted to the current user. It never
starts another updater. There is no HTTP management route. If multiple
instances use the same application directory and account, assign each
a separate data root and a distinct `IPINFO_INSTANCE` environment variable.
Use the same value in the corresponding CLI process.

Per-file results go to standard output as JSON. Errors go to standard error.

| Exit code | Meaning |
|---|---|
| 0 | Command succeeded |
| 1 | Update denied, busy, failed or partially failed |
| 2 | Invalid arguments |
| 3 | Local API unavailable, connection interrupted or timed out |
| 130 | Client cancelled |

## Health Checks

`/health/live` returns HTTP 200 and `{"status":"Healthy"}` while the process
can answer requests. Use `/health/ready` for traffic and deployment checks.

| Readiness | HTTP | Condition |
|---|---|---|
| Healthy | 200 | All enabled files are usable |
| Degraded | 200 | At least one location file works and all configured requirements are met, but some files are unavailable |
| Unhealthy | 503 | No usable location file or a required provider or IP family is unavailable |

Readiness requires every file of a required provider. For example, requiring
`ip2region` requires both families. To accept IPv6 from any location provider,
set `HealthChecks__RequiredIpVersions__0=6`. ASN alone cannot satisfy location
coverage. An individual lookup may still return 422 or 503 while readiness
returns 200.

## Logging and metrics

Production and container logs use JSON. Local Development uses readable
console output. Configure retention and rotation on the host. Query success
logs are off by default. Set `QueryLogging:Enabled=true` to enable them.
`IncludeQueryIp` defaults to true. `IncludeClientIp`, `IncludeLocation` and
`IncludeUserAgent` default to false. These switches are independent within
`QueryLogging`. IPInfo suppresses framework request URL logging. Check reverse
proxy access logs separately for addresses and query strings.

The .NET meter `IPInfo` publishes `ipinfo.lookups` and
`ipinfo.lookup.duration` (seconds) by HTTP status, `ipinfo.database.available`
(1 or 0) and `ipinfo.update.failures` by database key, and
`ipinfo.rate_limit.rejections`. Metrics use bounded tags and stay local unless
you configure a collector. There is no public metrics route.

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- A writable data root for automatic downloads or local files for offline use. The examples below use four fixed paths.

### Run Locally

```bash
# Clone the repository
git clone https://github.com/ediwang/IPInfo.git
cd IPInfo

export IpDatabases__Providers__DbIpCityLite__Path=/data/city.mmdb
export IpDatabases__Providers__DbIpAsnLite__Path=/data/asn.mmdb
export IpDatabases__Providers__Ip2Region__IPv4Path=/data/4.xdb
export IpDatabases__Providers__Ip2Region__IPv6Path=/data/6.xdb
dotnet run --project src/IPInfo.csproj
```

On PowerShell:

```powershell
$env:IpDatabases__Providers__DbIpCityLite__Path = "E:\data\city.mmdb"
$env:IpDatabases__Providers__DbIpAsnLite__Path = "E:\data\asn.mmdb"
$env:IpDatabases__Providers__Ip2Region__IPv4Path = "E:\data\4.xdb"
$env:IpDatabases__Providers__Ip2Region__IPv6Path = "E:\data\6.xdb"
dotnet run --project src\IPInfo.csproj
```

Then verify:

```bash
curl http://localhost:5163/ip/8.8.8.8
curl http://localhost:5163/db-info
curl http://localhost:5163/health/live
curl http://localhost:5163/health/ready
```

### Deploy with Docker Compose

Use a Linux AMD64 host with Docker Compose and a Docker Engine that supports
`HEALTHCHECK --start-interval`. Run the commands from the directory containing `compose.yaml`.
One non-root container runs the API and the native database updater.
No environment file is required. The defaults publish port 8000 and use
DB-IP City Lite, DB-IP ASN Lite and both ip2region families. QQWry is off.

#### Choose an image

The default image is `ediwang.azurecr.io/ipinfo:3`. Pulling from Azure
Container Registry requires access to the repository. The default database
downloads require no license key. These are separate permissions.

For an account with pull access, once the 3.x release tag is published, run

```sh
docker login ediwang.azurecr.io
docker compose pull
```

For local testing or before the release tag exists, build from the repository
root and use the local image in the same terminal.

```sh
docker build --platform linux/amd64 -f src/Dockerfile -t ipinfo:local src
export IPINFO_IMAGE=ipinfo:local
```

#### Prepare storage and start the service

The default mount maps `/opt/docker/ip-info/data` on the host to `/data`.
On Docker Desktop, large read-only files on a Windows host bind mount can
significantly delay startup. Prefer a Docker volume or Linux-hosted storage
when startup time matters. The [validation report](tests/Validation/REPORT.md)
records the measured results and environment.
Create a dedicated writable directory before starting Compose. The following
example is for a new directory on Linux with standard Docker UID mapping.
For an existing directory, check ownership and grant the container user
read and write access to managed files and directories. Keep backups and
avoid sharing one data root between multiple writers.

```sh
export IPINFO_DATA_DIR=/opt/docker/ip-info/data
sudo install -d -o 1654 -g 1654 -m 0750 "$IPINFO_DATA_DIR"
docker compose config -q
docker compose up -d --wait --wait-timeout 360
docker compose ps
curl -fsS http://localhost:8000/health/ready
curl -fsS http://localhost:8000/db-info
docker compose exec ipinfo dotnet IPInfo.dll status
```

The image checks `http://127.0.0.1:8080/health/ready` using
`dotnet IPInfo.dll healthcheck` every 5 seconds during startup and every
30 seconds thereafter. Keep the internal HTTP port at 8080. Change
`IPINFO_PORT` to publish a different host port. A Degraded response passes
the probe. Check each file with `status` if you need every download to finish.
If startup times out, inspect `docker compose logs --tail 100 ipinfo` and
check mount permissions and outbound connectivity. Use `docker compose down`
to remove the container while keeping the host data directory.

#### Customize the deployment or run offline

- Copy `.env.example` to `.env` for persistent Compose substitutions.
  The minimal file supports the image, host port, data directory and three
  update settings shown there. Keep local credentials out of version control.
- Use `compose.example.yaml` as a standalone alternative for all provider,
  resolution, language, proxy, logging, health and rate-limit settings.
  Edit a local copy and use `docker compose -f compose.local.yaml` in place
  of `docker compose` for all commands. Only settings passed to the service
  environment affect the application.
- For a populated data directory, set `DatabaseUpdate__Enabled=false` and
  recreate the container. Existing versions remain usable. For an air-gapped
  installation, provide the image and data locally before launching.
- For operator-supplied files, uncomment the read-only `/inputs` mount and
  matching fixed paths in the full example. Set the host source directory,
  enable the corresponding providers and ensure UID 1654 can read each file.
  Disable unused providers. Fixed paths are never updated. Empty storage with
  downloads disabled requires at least one valid fixed location file for
  readiness. Legacy files stay in place until you explicitly configure them.

## Testing

```powershell
dotnet build src\IPInfo.csproj
dotnet test src\IPInfo.slnx
```

Tests use generated MMDB, XDB and QQWry fixtures and do not require a real database file.

The [optional validation lab](tests/Validation/REPORT.md) exercises a real
four-file deployment, sustained HTTP load, live replacement and failed updates.
It runs separately from the deterministic suite and requires local snapshots.

## Operations Notes

- Public addresses return 422 if no enabled location provider supports the
  address family, or 503 if all compatible files are unavailable. Invalid IP
  literals return 400. Special addresses return 200 even without database files.
- In Docker Compose deployments, the API user owns the writable data directory.
- `/health/live` stays available when the database is missing.
- `/health/ready` reflects location coverage and configured requirements.
- Request paths can contain IP addresses. Review framework and proxy logs before deployment.
- Do not commit real database files, deployment data, or registry credentials.

## License

This project is licensed under the terms of the [LICENSE](LICENSE) file.
See [DATA-LICENSES.md](DATA-LICENSES.md) for separate database terms and
attribution requirements.

## Build and release

CI builds and tests pushes and pull requests without publishing images.
The development image is tagged locally with the commit SHA. Official
publication is a separate manual workflow on `master`. It publishes the
project version and major tag to ACR after verification and environment
approval. See [RELEASE_NOTES.md](RELEASE_NOTES.md) for release and rollback
procedures. The `latest` tag is unchanged by the workflow.
