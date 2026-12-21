# Repository guidance

IPInfo is a .NET 10 ASP.NET Core Minimal API for offline IP geolocation.
Use PowerShell on Windows. Do not use Java, JDK or JRE.

## Layout

- `src/Program.cs` configures the host and pipeline.
- `src/Endpoints/` maps routes and embeds the OpenAPI document.
- `src/Networking/` parses, normalizes and classifies addresses.
- `src/Providers/` owns local database readers and reader switching.
- `src/Resolution/` combines geographic and network records.
- `src/Localization/` renders names from the embedded offline index.
- `src/DatabaseManagement/` validates, downloads and versions managed files.
- `src/Commands/` implements local status and update commands over a
  same-user named pipe.
- `src/Services/` contains lookup, proxy, health, metrics and update services.
- `tests/IPInfo.Tests/` contains deterministic unit and integration tests.
- `tests/Validation/` contains the opt-in real-data and load lab.

## Build and verify

```powershell
dotnet build src\IPInfo.csproj
dotnet test tests\IPInfo.Tests\IPInfo.Tests.csproj
```

For Docker changes, also run

```powershell
docker build --platform linux/amd64 -f src\Dockerfile src
docker compose config -q
docker compose -f compose.example.yaml config -q
```

Tests use generated fixtures. Keep real databases, deployment data and
credentials out of Git. The optional validation lab requires authorized local
snapshots and Docker.

## Implementation

- Keep handlers thin and put lookup, file and reload logic in services.
- Preserve public routes and JSON fields unless a breaking change is requested.
  Keep `src/Endpoints/openapi.json` and endpoint tests aligned.
- Preserve 16 standard fields including nulls. Detailed responses add language
  and source diagnostics.
- Normalize mapped IPv4 addresses consistently. Process forwarded headers once
  through `ClientIpResolver` and trust only configured peers by default.
- Special addresses bypass readers. Check availability for the requested
  family. Keep liveness independent of readiness and exempt both probes from
  rate limits.
- Never modify fixed paths. Validate managed files before atomic publication,
  and allow active readers to drain before disposal.
- QQWry uses little-endian reads, 24-bit offsets and CP936 decoding. Add
  focused fixtures when changing its parser.
- Prefer built-in .NET features and structured logging. Keep query logging
  opt-in and avoid addresses or secrets in metric tags and logs.

## Deployment and documentation

- Build Linux AMD64 images from the `src` context. The container runs as UID
  1654 and probes `/health/ready`.
- Keep the default Compose image on `ediwang.azurecr.io/ipinfo:3`.
- CI does not publish. The manual release workflow targets `master` and the
  `registry-release` environment. Follow [RELEASE_NOTES.md](RELEASE_NOTES.md)
  for release and rollback.
- Keep documentation in English. Update README, configuration examples and
  [DATA-LICENSES.md](DATA-LICENSES.md) when their behavior changes.
