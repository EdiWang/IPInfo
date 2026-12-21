# IPInfo

IPInfo is a self-hosted ASP.NET Core Minimal API for offline IPv4 and IPv6
geolocation. It combines DB-IP City Lite, DB-IP ASN Lite and ip2region records.
Optional QQWry support covers IPv4. Lookups return a single location with
independent ISP, ASN and organization fields.

## Quick start with Docker

Use Docker Compose on a Linux AMD64 host. The default image is
`ediwang.azurecr.io/ipinfo:3`, which requires ACR pull access. Once the image
is available, log in with an authorized account.

```sh
docker login ediwang.azurecr.io
docker compose pull
```

To build locally instead, run these commands from the repository root.

```sh
docker build --platform linux/amd64 -f src/Dockerfile -t ipinfo:local src
export IPINFO_IMAGE=ipinfo:local
```

Prepare a writable directory for the container user. This example creates a
new directory on Linux with the default Docker UID mapping.

```sh
export IPINFO_DATA_DIR=/opt/docker/ip-info/data
sudo install -d -o 1654 -g 1654 -m 0750 "$IPINFO_DATA_DIR"
docker compose config -q
docker compose up -d --wait --wait-timeout 360
curl -fsS http://localhost:8000/health/ready
curl -fsS http://localhost:8000/db-info
```

For an existing directory, check its permissions before starting. The API
downloads managed files on startup and periodically. Readiness can pass while
other files are still downloading. Check `status` for each file's state.
Use `docker compose logs --tail 100 ipinfo` to investigate startup failures.
`docker compose down` keeps the host data directory.

Copy [.env.example](.env.example) to `.env` for optional image, port,
directory and update settings. [compose.example.yaml](compose.example.yaml)
shows the full configuration, including read-only fixed files and proxy
settings. Use a local copy with `docker compose -f compose.local.yaml`.

## API

| Route | Behavior |
|---|---|
| `GET /`, `GET /ip` | Look up the caller |
| `GET /ip/{ip}` | Look up an IPv4 or IPv6 address |
| `GET /ip/plain` | Return the normalized caller address as text |
| `GET /db-info` | Return public database status and attribution |
| `GET /health/live` | Check process liveness |
| `GET /health/ready` | Check usable location coverage and configured requirements |
| `GET /openapi/v3.json` | Download the OpenAPI 3.1 document |

```sh
curl 'http://localhost:8000/ip/8.8.8.8'
curl 'http://localhost:8000/ip/223.5.5.5?provider=ip2region&lang=en&details=true'
curl -H 'Accept-Language: zh-CN' 'http://localhost:8000/ip/2606:4700:4700::1111'
```

Lookup options are `provider`, `lang` and `details`. A provider restricts
the lookup to one enabled source. IDs are `dbip-city-lite`, `dbip-asn-lite`,
`ip2region` and `qqwry`. Languages are `en`, `zh-CN` and `original`.
An explicit language takes precedence over `Accept-Language` and the default.

Standard responses contain 16 fields, including nulls. `found` indicates
geographic identity. An ASN-only result may have network data with
`found=false`. With `details=true`, the response also includes `language`,
`fieldLanguages`, `fieldSources` and original `sources` records. Coordinates
are approximate. See the OpenAPI document for the full schema.

Invalid addresses or options return 400. Unsupported address families return
422. Unavailable compatible providers can return 503. Special addresses return
their classification without opening a database. Rate limits return 429 with
`Retry-After`.

## Configuration and operations

Use .NET configuration keys in JSON or replace `:` with `__` in environment
variables. See [the full Compose example](compose.example.yaml) for all keys.

| Setting | Default | Purpose |
|---|---|---|
| `IpDatabases:DataDirectory` | `/data` | Managed file root |
| `IpDatabases:Providers:<name>:Enabled` | On except `Qqwry` | Enable a provider |
| `DatabaseUpdate:Enabled` | `true` | Permit downloads, including manual updates |
| `DatabaseUpdate:Automatic` | `true` | Check at startup and periodically |
| `DatabaseUpdate:DefaultIntervalHours` | `24` | Check interval |
| `Resolution:Mode` | `Merge` | Geographic merge or `Fallback` |
| `Localization:DefaultLanguage` | `en` | Default display language |
| `ForwardedHeaders:Mode` | `Trusted` | Proxy trust policy |
| `RateLimiting:PerIpPerSecond` | `10` | Per-client limit |
| `RateLimiting:GlobalPerSecond` | `100` | Global limit |

Provider names are `DbIpCityLite`, `DbIpAsnLite`, `Ip2Region` and `Qqwry`.
At least one location provider must be enabled. Configure `Path` for a fixed
MMDB or QQWry file and `IPv4Path` / `IPv6Path` for fixed XDB files. Fixed
files can be mounted read-only. Restart after replacing them.

For offline operation, set `DatabaseUpdate__Enabled=false` and supply
authorized local files or an existing managed directory. The updater keeps
current and previous validated versions. Give each data root one writer and
back up the entire directory. Windows-hosted bind mounts under Docker Desktop
can delay startup significantly. See the [validation report](tests/Validation/REPORT.md).

Configure `ForwardedHeaders:KnownProxies` or `KnownNetworks` for trusted
proxy peers. The default ignores forwarded claims from untrusted peers.
IPv6 rate limiting groups clients by /64 by default. Query logging is opt-in.
Use `/health/ready` for traffic checks. A degraded response passes when a
location file works and configured requirements are met.

The local CLI talks to the running service as the same OS user.

```sh
docker compose exec ipinfo dotnet IPInfo.dll status
docker compose exec ipinfo dotnet IPInfo.dll update
docker compose exec ipinfo dotnet IPInfo.dll update --provider ip2region --force
```

Commands return JSON. Exit codes are 0 for success, 1 for update failure or
denial, 2 for invalid arguments, 3 for unavailable IPC and 130 for cancellation.
`--force` respects download permissions and validation.

## Local development

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download). Set a writable
data directory before running outside the container.

```powershell
$env:IpDatabases__DataDirectory = Join-Path $PWD "data"
dotnet run --project src\IPInfo.csproj
```

The HTTP launch profile uses `http://localhost:5163`.

```powershell
dotnet build src\IPInfo.csproj
dotnet test tests\IPInfo.Tests\IPInfo.Tests.csproj
```

Tests use generated fixtures. The [optional validation lab](tests/Validation/REPORT.md)
requires authorized local snapshots and Docker.

## Architecture

The API normalizes addresses, then resolves records from local MMDB, XDB or
QQWry readers. The resolver combines compatible geography and independent
network fields. The offline localizer renders names. Managed updates validate
new files before switching readers and allow existing lookups to finish.

## Licenses and releases

The application is [MIT licensed](LICENSE). Database terms and attribution are
listed in [DATA-LICENSES.md](DATA-LICENSES.md). Web pages using DB-IP results
must credit and link to [DB-IP](https://db-ip.com/).

CI builds and tests without publishing. Official publication is a manual
workflow on `master`. See [RELEASE_NOTES.md](RELEASE_NOTES.md) for breaking
changes, release configuration and rollback.
