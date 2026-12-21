# AGENTS.md

This file gives coding agents project-specific guidance for this repository.
It applies to the whole repo unless a more specific `AGENTS.md` is added in a
subdirectory.

## Project Overview

IPInfo is a lightweight ASP.NET Core Minimal API that resolves IPv4 and IPv6 location
data from DB-IP City Lite, ip2region and optional QQWry. DB-IP ASN Lite supplies ASN and organization data. See PLAN.md for the 3.0 target and batch status.

Core behaviors:

- `GET /` and `GET /ip` resolve the caller's IP address.
- `GET /ip/{ip}` resolves a specific IPv4 or IPv6 address.
- `GET /ip/plain` returns the normalized caller address without a lookup.
- `GET /openapi/v3.json` serves the embedded API document.
- `GET /db-info` returns status and public metadata per enabled file.
- `GET /health/live` reports process liveness.
- `GET /health/ready` requires a usable location file and configured provider
  and family requirements. Partial coverage can be Degraded with HTTP 200.
- The API supports reverse proxy scenarios with `X-Forwarded-For`.
- The API has both global and per-client-IP fixed-window rate limits.
- All readers load local files. Managed files activate immediately. Fixed paths require restart.
- The API checks managed databases at startup and periodically when updates
  are enabled.
- Errors should be returned as RFC 7807-style Problem Details where practical.

## Repository Layout

- `src/` contains the ASP.NET Core application.
- `tests/IPInfo.Tests/` contains xUnit v3 unit and integration tests.
- `src/Program.cs` owns host setup, DI, middleware, rate limiting, forwarded
  headers, and high-level pipeline/endpoint mapping calls.
- `src/Endpoints/IpInfoEndpoints.cs` maps the public API endpoints and keeps
  endpoint handlers thin.
- `src/Networking/` parses, normalizes and classifies addresses before lookup.
- `src/Services/QqwryDb.cs` parses the QQWry binary database. Treat this code
  carefully: it uses little-endian numeric reads, 24-bit offsets, and CP936
  string decoding.
- `src/Providers/LocalDatabase.cs` switches readers and drains active lookups.
- `src/DatabaseManagement/VersionStore.cs` owns version files and metadata.
- `src/Services/IpLookupService.cs` maps database results into the public API
  model.
- `src/Services/ClientIpResolver.cs` centralizes caller IP resolution for
  endpoint handlers, logging, and rate-limiting partition keys.
- `src/Services/DbAvailabilityLogState.cs` prevents repeated per-request error
  logs while the database is unavailable.
- `src/Services/DatabaseStatus.cs` supplies readiness and public metadata.
- `src/Services/OperationalPipeline.cs` registers probes, metrics and limits.
- `src/Services/ProblemDetailsResponse.cs` writes consistent
  `application/problem+json` responses for middleware-level failures.
- `src/Models/IpLookupResponse.cs` defines standard and detailed JSON.
- Keep `src/Endpoints/openapi.json` and endpoint tests aligned with the routes.
- `src/DatabaseManagement/` acquires and validates managed files.
- `src/Commands/` handles status and update requests over same-user named pipes.
  Keep CLI dispatch before web host construction. Only the running service
  writes databases. Scheduled and manual requests share DatabaseUpdates.
- `src/Services/IpDatabaseUpdater.cs` runs the updater in the API container.
- `compose.yaml` runs a single API container with automatic database updates.
- `compose.example.yaml` is a standalone full configuration. `.env.example`
  lists the optional substitutions supported by the minimal stack.
- `.github/workflows/ci.yml` builds and tests without publishing.
  `release.yml` publishes version and major tags only on an authorized
  manual run from `master`. See RELEASE_NOTES.md before changing `latest`.
- `DATA-LICENSES.md` documents separate database terms and attribution.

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

See README.md for managed storage and fixed paths. For QQWry-only runs,
disable the three default providers and enable QQWry. Managed QQWry versions
live under `/data/qqwry/`.

To read a fixed file, use the following configuration.

```powershell
$env:IpDatabases__Providers__Qqwry__Enabled = "true"
$env:IpDatabases__Providers__Qqwry__Path = "E:\path\to\qqwry.dat"
dotnet run --project src\IPInfo.csproj
```

Rate limiting defaults live in `src/appsettings.json`:

- `RateLimiting:PerIpPerSecond` defaults to `10`.
- `RateLimiting:GlobalPerSecond` defaults to `100`.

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
- Preserve 16 standard fields, including nulls. Detailed responses add four
  fields. Source records retain their original names.
- Keep IPv4 and IPv6 validation, mapped address handling and tests consistent.
- Keep `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)` because
  QQWry strings require CP936/GBK decoding.
- Be cautious with `QqwryDb` offset arithmetic. Add focused tests or a small
  fixture before changing binary parsing logic.

## Operational Guidelines

- Process X-Forwarded-For once in ClientIpResolver. Default Trusted mode walks
  right to left through configured peers only. Disabled uses the peer and
  TrustAll explicitly opts into leftmost behavior.
- Keep availability checks specific to the requested address family. Special
  addresses bypass lookup. Public addresses return 422 for unsupported families
  and 503 if all compatible location files are unavailable.
- Keep liveness and readiness independent of lookup checks.
- Docker and deployment readiness checks should use `/health/ready`, not
  `/health/live`.
- `/db-info` returns 200 even when all files are unavailable. Keep paths,
  filenames, private download URLs and credentials out of public metadata.
- Exempt both health probes from rate limits. Preserve independent global
  and per-client limits and group IPv6 clients by the configured prefix.
- Keep detailed query logging opt-in. Avoid addresses in metric tags.
- `QqwryDbProvider` rejects suspiciously small files to avoid reading partially
  written databases. Keep this protection when changing reload behavior.
- The native updater writes temporary files beside their destination and uses
  same-filesystem rename after validating the content. Never write to fixed paths.
- Avoid logging secrets or full request payloads. Consider IP addresses in request paths.

## Docker And Deployment Notes

- `src/Dockerfile` builds the API image from the `src` context.
- `compose.yaml` expects `/opt/docker/ip-info/data` on the host and mounts it
  read-write at `/data` for the API container's non-root user.
- The image runs `dotnet IPInfo.dll healthcheck` against
  `http://127.0.0.1:8080/health/ready`. Keep this command independent of
  web host construction, updater startup and public proxy settings.
- Build Linux AMD64. Run as the base image user (UID 1654). Prepare bind
  mounts explicitly. Keep the default Compose image on the major 3 tag.
- Keep a current and previous version in each managed directory. Never poll
  external files or modify an operator-supplied database.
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
