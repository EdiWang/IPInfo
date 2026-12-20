# IPInfo

IPInfo is an ASP.NET Core Minimal API for offline IP geolocation.

The 3.0 development branch reads local DB-IP City Lite, DB-IP ASN Lite and
ip2region files for IPv4 and IPv6. Optional QQWry supports IPv4. HTTP location
queries support both families with the array response shown below. ASN is available only
to internal consumers. See the [implementation plan](PLAN.md) for the target API.
Forwarded addresses are ignored until trusted proxies are configured.

## Features

- Detect the caller's IPv4 or IPv6 address
- Look up geolocation (country, area, ISP) for the caller or a specified IPv4 or IPv6 address
- Supports reverse proxy environments via `X-Forwarded-For` header
- Built-in rate limiting (per-IP and global)
- Returns structured JSON responses with [RFC 7807](https://datatracker.ietf.org/doc/html/rfc7807) Problem Details on errors
- Hot-reloads QQWry files. Restart after replacing MMDB or XDB files
- Liveness and database readiness health checks
- Docker-ready

## API Endpoints

| Method | Path            | Description                          |
|--------|-----------------|--------------------------------------|
| GET    | `/`             | Detect the caller's IP and look up geolocation |
| GET    | `/ip`           | Detect the caller's IP and look up geolocation |
| GET    | `/ip/{ip}`      | Look up an IPv4 or IPv6 address      |
| GET    | `/db-info`      | Return public database file metadata |
| GET    | `/health/live`  | Process liveness check               |
| GET    | `/health/ready` | Database readiness check             |

### Example Response with QQWry only

```json
{
  "queryIp": "8.8.8.8",
  "clientIpV4": "8.8.8.8",
  "clientIpV6": null,
  "country": ["美国"],
  "area": [""],
  "isp": ["Google LLC"]
}
```

The `country`, `area`, and `isp` arrays contain one value per configured
location provider in catalog order. ASN has no array entry. The response intentionally does not
include provider names or data-source labels.

Special addresses bypass database lookup. This includes the documentation
address in the example below. Public IPv6 addresses use DB-IP City Lite or
the IPv6 ip2region file. Try `GET /ip/2606:4700:4700::1111`.

```json
{
  "queryIp": "2001:db8::8",
  "clientIpV4": null,
  "clientIpV6": "2001:db8::8",
  "country": [""],
  "area": [""],
  "isp": [""]
}
```

### `/db-info` Response

```json
{
  "databases": [
    {
      "fileName": "qqwry.dat",
      "sizeMb": 10.42,
      "lastUpdatedUtc": "2025-01-01T00:00:00Z",
      "available": true
    }
  ]
}
```

`/db-info` is public but does not expose the full configured database path. If
all configured databases are unavailable, it returns `HTTP 503`.

### Error Response (RFC 7807)

```json
{
  "type": "https://tools.ietf.org/html/rfc7807",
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

When exceeded, the API returns `HTTP 429 Too Many Requests`.

Per-IP limiting, logging and self lookup share one normalized address.
IPv4-mapped IPv6 addresses are normalized to IPv4.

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
| `IpDatabases:Providers:Qqwry:AutoUpdate` | `false` | Enable the bundled QQWry updater in Compose |
| `DatabaseUpdate:Enabled` | `true` | Permit database downloads |
| `DatabaseUpdate:Automatic` | `true` | Permit scheduled updates |
| `RateLimiting:PerIpPerSecond` | `10` | Per-client IP requests per second |
| `RateLimiting:GlobalPerSecond` | `100` | Global requests per second |
| `IpDb:ReloadIntervalSeconds` | `60` | Current QQWry file polling interval |

`IpDb:ReloadIntervalSeconds` must be positive. Invalid values fall back to the
default interval and are logged as warnings.

## Health Checks

`/health/live` reports whether the process can answer requests. It does not
require the database.

`/health/ready` requires all configured database providers to be loaded and is
used by Docker Compose and the VM deployment script.

## Getting Started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Local files for the enabled providers. The default readers expect the four files below. Compose uses QQWry only.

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

### Run with Docker

```bash
docker build -t ipinfo:local -f src/Dockerfile src
docker run -d -p 8080:8080 -e IpDatabases__Providers__DbIpCityLite__Enabled=false -e IpDatabases__Providers__DbIpAsnLite__Enabled=false -e IpDatabases__Providers__Ip2Region__Enabled=false -e IpDatabases__Providers__Qqwry__Enabled=true -v /path/to/qqwry.dat:/data/qqwry.dat:ro ipinfo:local
```

### Run with Docker Compose

`compose.yaml` runs one container. The API starts the bundled updater when it
starts and again each day at 03:00 in the host's local timezone. Database files
are kept in `/opt/docker/ip-info/data` (or `IPINFO_DATA_DIR`) and mounted at
`/data`. The API container runs as a non-root user, so prepare a writable data
directory before using Compose directly:

```bash
sudo install -d -o 1654 -g 1654 /opt/docker/ip-info/data
```

```bash
docker compose up -d
docker compose ps
curl http://localhost:8000/health/ready
```

`compose.yaml` enables QQWry. Set `QQWRY_URL` to override its download source.
The updater keeps the old database if a download fails and replaces
changed files atomically. The API hot-reloads the new files without restarting.

| Updater setting | Default | Purpose |
|----------------|---------|---------|
| `SCHEDULE_TIME` | `03:00` | Daily update time in the host's local timezone |
| `QQWRY_URL` | Latest QQWry release | Optional QQWry download URL |

### Deploy to a VM

`deploy-vm.sh` copies `compose.yaml` into the deploy directory, pulls the API
image, moves existing database files into its dedicated `data` subdirectory,
sets the directory's ownership for the non-root API user, starts the container,
and waits for `/health/ready`. The API performs the initial update.
Use this script when upgrading an installation whose database files are directly
under `/opt/docker/ip-info`.

```bash
./deploy-vm.sh
```

Override the deploy directory when needed:

```bash
DEPLOY_DIR=/opt/docker/ip-info ./deploy-vm.sh
```

## Testing

```powershell
dotnet build src\IPInfo.csproj
dotnet test src\IPInfo.slnx
```

Tests use generated MMDB, XDB and QQWry fixtures and do not require a real database file.

## Operations Notes

- Public addresses return 422 if no enabled location provider supports the
  address family, or 503 if all compatible files are unavailable. Invalid IP
  literals return 400. Special addresses return 200 even without database files.
- If a previously loaded database briefly disappears during hot reload polling,
  the API keeps serving from the in-memory database for a few consecutive checks
  before marking the database unavailable.
- In Docker Compose deployments, the API user owns the writable data directory.
- `/health/live` stays available when the database is missing.
- `/health/ready` returns unhealthy when any configured database is missing.
- Lookup logs include client IP, query IP, location fields, and user agent.
- Do not commit real database files, deployment data, or registry credentials.

## License

This project is licensed under the terms of the [LICENSE](LICENSE) file.
