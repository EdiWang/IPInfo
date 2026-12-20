# AGENTS.md

This file gives coding agents project-specific guidance for this repository.
It applies to the whole repo unless a more specific `AGENTS.md` is added in a
subdirectory.

## Project Overview

IPInfo is a lightweight ASP.NET Core Minimal API that resolves IPv4 location
data from DB-IP City Lite, ip2region and optional QQWry. DB-IP ASN Lite supplies network data internally. See PLAN.md for the 3.0 target and batch status.

Core behaviors:

- `GET /` and `GET /ip` resolve the caller's IPv4 address.
- `GET /ip/{ipV4}` resolves a specific IPv4 address.
- `GET /db-info` returns metadata for the configured database file.
- `GET /health/live` reports process liveness.
- `GET /health/ready` reports readiness and requires all enabled files to be
  available.
- The API supports reverse proxy scenarios with `X-Forwarded-For`.
- The API has both global and per-client-IP fixed-window rate limits.
- All readers load local files. Only QQWry supports hot reload at present.
- In Compose, the API runs the bundled database updater on startup and daily.
- Errors should be returned as RFC 7807-style Problem Details where practical.

## Repository Layout

- `src/` contains the ASP.NET Core application.
- `tests/IPInfo.Tests/` contains xUnit v3 unit and integration tests.
- `src/Program.cs` owns host setup, DI, middleware, rate limiting, forwarded
  headers, and high-level pipeline/endpoint mapping calls.
- `src/Endpoints/IpInfoEndpoints.cs` maps the public API endpoints and keeps
  endpoint handlers thin.
- `src/Middleware/QqwryDbAvailabilityMiddlewareExtensions.cs` gates normal API
  requests when the database is unavailable while allowing health endpoints to
  report their own status.
- `src/Services/QqwryDb.cs` parses the QQWry binary database. Treat this code
  carefully: it uses little-endian numeric reads, 24-bit offsets, and CP936
  string decoding.
- `src/Services/QqwryDbProvider.cs` owns the current in-memory database and
  atomically swaps it during reloads.
- `src/Services/QqwryDbWatcher.cs` is the `BackgroundService` that polls for
  database changes.
- `src/Services/IpLookupService.cs` maps database results into the public API
  model.
- `src/Services/ClientIpResolver.cs` centralizes caller IPv4 resolution for
  endpoint handlers, logging, and rate-limiting partition keys.
- `src/Services/IpDbReloadOptions.cs` validates database reload interval
  configuration.
- `src/Services/DbAvailabilityLogState.cs` prevents repeated per-request error
  logs while the database is unavailable.
- `src/Services/QqwryDbHealthCheck.cs` implements the readiness dependency
  check for enabled databases.
- `src/Services/ProblemDetailsResponse.cs` writes consistent
  `application/problem+json` responses for middleware-level failures.
- `src/Models/IpLocationResult.cs` is the public response DTO.
- `src/update.sh` downloads and atomically replaces configured database files.
- `src/Services/IpDatabaseUpdater.cs` runs the updater in the API container.
- `compose.yaml` runs a single API container with automatic database updates.
- `deploy-vm.sh` migrates existing database files, prepares writable storage,
  and starts the single-container stack.
- `.github/workflows/` builds and pushes the API Docker image to Azure
  Container Registry on pushes to `master`.

## Build And Run

Use PowerShell on Windows unless the task specifically targets the Linux shell
scripts.

Common commands:

```powershell
cd src
dotnet restore
dotnet build
dotnet run
```

The app targets `net10.0`. Do not downgrade the target framework or Docker base
images unless the user explicitly asks for that migration.

See README.md for the default MMDB and XDB paths. For QQWry-only runs, disable the three default providers and enable QQWry. With no explicit file path the reader uses:

```text
/data/qqwry.dat
```

Override it with configuration, for example:

```powershell
$env:IpDatabases__Providers__Qqwry__Enabled = "true"
$env:IpDatabases__Providers__Qqwry__Path = "E:\path\to\qqwry.dat"
dotnet run --project src\IPInfo.csproj
```

Rate limiting defaults live in `src/appsettings.json`:

- `RateLimiting:PerIpPerSecond` defaults to `10`.
- `RateLimiting:GlobalPerSecond` defaults to `100`.

Database reload polling can be configured with:

- `IpDb:ReloadIntervalSeconds`, defaulting to `60` in code.

## Architecture Guidelines

- Keep the app as a Minimal API unless there is a clear reason to introduce
  controllers.
- Keep route handlers thin. Put lookup, parsing, reload, and file concerns in
  services.
- Keep `Program.cs` readable. If endpoint or registration logic grows, extract
  cohesive extension methods rather than mixing unrelated concerns inline.
- Keep endpoint mapping in `IpInfoEndpoints` unless a new feature has a clear
  separate boundary.
- Preserve the current public endpoint paths and JSON contract unless the user
  asks for a breaking change.
- `IpLocationResult.Area` is currently returned as an empty string, while the
  QQWry second location string is exposed as `Isp`. Do not "clean this up"
  casually; it is part of the current response shape shown in `README.md`.
- Public location queries are IPv4-only today. If IPv6 support is added, update validation,
  `ResolveClientIpV4`, service naming, README examples, and tests/docs together.
- Keep `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` because
  QQWry strings require CP936/GBK decoding.
- Be cautious with `QqwryDb` offset arithmetic. Add focused tests or a small
  fixture before changing binary parsing logic.

## Operational Guidelines

- The app intentionally accepts forwarded headers from any proxy by clearing
  `KnownIPNetworks` and `KnownProxies`; this supports Docker/Kubernetes style
  deployments. Revisit this only with deployment context.
- `X-Forwarded-For` handling uses the leftmost value as the original client.
  Preserve this behavior unless changing proxy trust semantics deliberately.
- Keep client IP resolution centralized in `ClientIpResolver`; do not duplicate
  X-Forwarded-For parsing in `Program.cs` or endpoint handlers.
- The database availability middleware returns `503` when no IPv4 location
  provider is available. Do not let missing database files become unhandled exceptions
  for normal API requests.
- Health endpoints must bypass the database availability middleware so
  `/health/live` and `/health/ready` can report their own health status.
- Docker and deployment readiness checks should use `/health/ready`, not
  `/health/live`.
- `/db-info` is public, but must not expose the full configured database path.
  It should still return `503` when the database is unavailable.
- Invalid `IpDb:ReloadIntervalSeconds` values should fall back to the default
  interval and log a warning instead of breaking the hosted service.
- `QqwryDbProvider` rejects suspiciously small files to avoid reading partially
  written databases. Keep this protection when changing reload behavior.
- The bundled updater writes to a temp file and uses `mv` for atomic
  replacement. Keep that pattern; it works with the app-side reload guard.
- Avoid logging secrets or full request payloads. Existing lookup logs include
  client IP, query IP, location fields, and user agent.

## Docker And Deployment Notes

- `src/Dockerfile` builds the API image from the `src` context.
- `compose.yaml` expects `/opt/docker/ip-info/data` on the host and mounts it
  read-write at `/data` for the API container's non-root user.
- The API container healthcheck calls `http://127.0.0.1:8080/health/ready`.
- The API container's updater writes database files and companion metadata
  such as `.sha256`, `.version`, and `.updated_at`.
- Do not commit real database files, generated deployment data, or registry
  credentials.

## Testing And Verification

For code changes, at minimum run:

```powershell
dotnet build src\IPInfo.csproj
```

For parser or service changes, run the xUnit v3 test project:

```powershell
dotnet test tests\IPInfo.Tests\IPInfo.Tests.csproj
```

Tests should use small generated fixtures and must not commit real `qqwry.dat`
files.

Endpoint tests use `WebApplicationFactory<Program>` with generated fixture
databases. Keep `public partial class Program;` available for this integration
test entry point.

When endpoint behavior changes, verify manually with a real or fixture
`qqwry.dat`:

```powershell
$env:IpDatabases__Providers__Qqwry__Enabled = "true"
$env:IpDatabases__Providers__Qqwry__Path = "E:\path\to\qqwry.dat"
dotnet run --project src\IPInfo.csproj
```

Then exercise:

```powershell
curl.exe http://localhost:5163/
curl.exe http://localhost:5163/ip/8.8.8.8
curl.exe http://localhost:5163/db-info
```

Adjust the port to match the launch profile or `ASPNETCORE_URLS` in use.

For Docker-oriented changes, build the relevant image from the same context used
by the GitHub workflow:

```powershell
docker build -f src\Dockerfile src
```

## Style Guidelines

- Follow the existing C# style: file-scoped namespaces, nullable enabled,
  implicit usings, small sealed service classes, and primary constructors where
  already used.
- Prefer structured logging with message templates over string interpolation.
- Prefer `Results.Problem` or Problem Details-compatible JSON for API errors.
- For middleware-level Problem Details responses, prefer
  `ProblemDetailsResponse.WriteAsync` so the content type stays consistent.
- Prefer built-in ASP.NET Core features over new dependencies.
- Keep comments useful and short. The existing code uses comments to mark major
  sections and explain non-obvious binary/database safeguards.
- Do not reformat unrelated files or churn generated Docker/solution metadata.
