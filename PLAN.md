# IPInfo 3.0 implementation plan

**Current work** — B0 technical verification on `codex/ipinfo-3.0`. B1 requires explicit owner acceptance of B0 and permission to proceed.

**Baseline** — IPInfo 2.1.0 at `8fef004` on `master`. This is the target design for 3.0. Existing binaries, documentation, workflows and deployment settings still describe 2.x.

## Start here

This document defines the target behavior and the work remaining. Read the repository instructions in `AGENTS.md`, check `git status --short --branch` and the latest commits, then consult the progress table in section 12. Continue only the authorized batch. Preserve unrelated changes. Use PowerShell on Windows and .NET 10. Keep experiments and downloaded files outside the checkout. Do not introduce a JVM dependency.

The current application lives in `src`. Inspect `Program.cs`, `Endpoints/IpInfoEndpoints.cs`, `Models/IpLocationResult.cs`, `Services/IpDatabaseProviderOptions.cs`, `Services/IpLookupService.cs` and `Services/IpDatabaseProviderCollection.cs` for the existing contracts and wiring. File loading and update behavior live under `src/Services` and `src/update.sh`. Deployment starts at `compose.yaml`, `src/Dockerfile` and `.github/workflows/api-docker-image.yml`. Use `tests/IPInfo.Tests` for regression coverage. Some repository guidance describes 2.x behavior that 3.0 deliberately replaces, including route payloads, address support, proxy trust, readiness and reloads. Follow the 3.0 requirements for those changes.

Examples illustrate contracts. Treat measurements and package choices as provisional until verified. Update the current state and remaining work in place so a new contributor can resume without conversation history.

## Contents

1. [Scope and release constraints](#1-scope-and-release-constraints)
2. [HTTP contract](#2-http-contract)
3. [Address handling and request outcomes](#3-address-handling-and-request-outcomes)
4. [Providers and resolution](#4-providers-and-resolution)
5. [Offline localization](#5-offline-localization)
6. [Application architecture](#6-application-architecture)
7. [Database lifecycle and CLI](#7-database-lifecycle-and-cli)
8. [Configuration and deployment](#8-configuration-and-deployment)
9. [Health, operations and privacy](#9-health-operations-and-privacy)
10. [Verification and performance](#10-verification-and-performance)
11. [Delivery and release](#11-delivery-and-release)
12. [Batch acceptance and progress](#12-batch-acceptance-and-progress)

## 1. Scope and release constraints

- Build a lightweight, open-source, self-hosted IP lookup service. Default deployment uses one container, local files and no external application database, cache or management server. Support standalone .NET hosting as well. Lookups work offline. Only explicitly enabled database acquisition needs outbound access.
- Enable DB-IP City Lite, DB-IP ASN Lite and ip2region by default. Keep QQWry and MaxMind GeoLite2 City optional and disabled by default. The default data sources require no account or license key.
- Keep the existing `MaxMind.GeoIP2` .NET reader for compatible MMDB files. Selecting DB-IP data does not require a MaxMind data subscription. Verify both MMDB editions in B0.
- Release as **3.0** with breaking changes on existing routes. Replace the parallel array response. No legacy API, compatibility routes or version prefix.
- Allow any combination of enabled providers, including a single location provider. Keep the response schema constant regardless of provider count.
- At least one location provider must be enabled. Reject an empty or ASN-only service configuration at startup. A valid configuration can start with missing files.
- Keep attribution out of ordinary lookup JSON. Publish applicable source, license, attribution and link requirements in the README, API documentation, data license documentation and `/db-info`. Explain downstream web display obligations. Verify rights for each dataset separately from its reader software before distribution.
- Provide no 2.x migration support, migration command, conversion tool or dedicated migration guide. Treat deployment as a new major version.
- Remove `DBPath`, indexed provider configuration, `IpDb:ReloadIntervalSeconds`, the file watcher, legacy updater and shell environment parsing, old sidecar readers (`.sha256`, `.version`, `.updated_at`), array DTOs, obsolete tests and guidance, `src/update.sh` and `deploy-vm.sh`. Never automatically delete, move or rewrite the operator's old files.
- Maintain this single English `PLAN.md` through development. Record evidence, commits and owner acceptance by batch. Prepare user-facing English references in B13.

## 2. HTTP contract

Keep the existing public route layout. Support the same lookup options on self and explicit address lookups.

| GET route | Behavior |
|---|---|
| `/`, `/ip` | Resolve the caller and return the standard lookup response |
| `/ip/{ip}` | Resolve an explicit IPv4 or IPv6 address |
| `/ip/plain` | Return the caller's normalized address as `text/plain` without database access |
| `/db-info` | Public database metadata, including when no file is usable |
| `/health/live`, `/health/ready` | Process liveness and database readiness |
| `/openapi/v3.json` | OpenAPI JSON for the current major release |

- Make `/ip/plain` a literal route. Do not add arbitrary single-field routes.
- Single-address queries only. No batch endpoint.
- Publish OpenAPI JSON only. Describe query options, nullable fields, detailed responses, language headers, examples and errors. No interactive documentation UI.
- Use flat camelCase fields in the standard response.
- Return only the target address. Remove `queryIp`, `clientIpV4` and `clientIpV6`. Caller identity remains available internally for self lookup, limiting and optional logging.
- Include continent, country, first-level region, city and coordinate fields. Retire the combined `area` string. No district or postal code in the 3.0 schema.
- Every successful standard lookup returns all **16** properties. Represent missing values with JSON `null`. Preserve numeric zero where valid.

```json
{
  "ip": "8.8.8.8",
  "ipVersion": 4,
  "ipType": "public",
  "found": true,
  "continentCode": "NA",
  "continent": "North America",
  "countryCode": "US",
  "country": "United States",
  "regionCode": "US-CA",
  "region": "California",
  "city": "Mountain View",
  "latitude": 37.386,
  "longitude": -122.084,
  "isp": "Google LLC",
  "asn": 15169,
  "organization": "Google LLC"
}
```

| Fields | JSON type | Meaning |
|---|---|---|
| `ip`, `ipType` | string | Canonical target address and address class |
| `ipVersion` | integer | 4 or 6 after normalization |
| `found` | boolean | At least one usable country, region or city identification |
| `continentCode`, `continent` | string or null | Continent code and display name |
| `countryCode`, `country` | string or null | ISO 3166-1 alpha-2 identifier and display name |
| `regionCode`, `region`, `city` | string or null | Subdivision identifier and administrative names |
| `latitude`, `longitude` | number or null | Approximate location, both present or both null |
| `isp`, `organization` | string or null | Independent source names for service provider and ASN holder |
| `asn` | integer or null | Numeric autonomous system number |

Emit a verified full ISO 3166-2 code such as `CN-ZJ`, `US-CA` or `JP-13`. Preserve leading zeros. Return null for uncertain mappings. Never blindly concatenate a country and a vendor code.

### Lookup options and diagnostics

- Support `?provider=ip2region`, `?details=true` and combinations with `lang`. Without a provider, apply the configured resolution policy.
- An explicit provider restricts the entire lookup to that provider. No fallback, supplementary ASN lookup or cross-provider translation. Local static dictionaries remain available.
- With both options, return only the selected provider in diagnostics. A request for `provider=dbip-asn-lite` is valid when enabled. Its network result can be populated while `found=false`.
- Detailed responses add `sources` and `fieldSources`. Show the independent original records and the provider that contributed each populated data field. Use statuses `found`, `notFound`, `unavailable`, `unsupported` and `error`. Include failures without physical paths, credentials, stack traces or internal configuration. No inferred conflict report.
- Return `Content-Language` for the negotiated display language. Detailed mode adds `language` and `fieldLanguages` for the actual display languages, including fallbacks. Mark unidentifiable languages as unknown. Keep provider provenance separate from translation. Do not claim that all fields are translated.

Illustrative extra properties for `GET /ip/223.5.5.5?provider=ip2region&lang=en&details=true`. These extend the standard object. The selected record contributes the location and the local dictionary renders Hangzhou in English.

```json
{
  "language": "en",
  "fieldLanguages": {
    "country": "en",
    "region": "en",
    "city": "en"
  },
  "fieldSources": {
    "countryCode": "ip2region",
    "country": "ip2region",
    "region": "ip2region",
    "city": "ip2region",
    "isp": "ip2region"
  },
  "sources": [
    {
      "provider": "ip2region",
      "status": "found",
      "countryCode": "CN",
      "country": "中国",
      "region": "浙江省",
      "city": "杭州市",
      "isp": "阿里"
    }
  ]
}
```

## 3. Address handling and request outcomes

- Support IPv4 and IPv6 throughout self and explicit queries, plain text, trusted proxy processing, address classification, rate limiting, provider selection, updates and diagnostics.
- Normalize IPv4-mapped IPv6 addresses to IPv4 for responses, logs, queries and partition keys. `::ffff:8.8.8.8` becomes `8.8.8.8` with version 4.
- Classify addresses locally. Cover IANA special-purpose ranges, more specific exceptions and range boundaries in both families. Keep stable machine-readable `ipType` values.

| Type | Examples or application |
|---|---|
| `public` | Ordinary globally routable addresses |
| `private` | RFC 1918 and IPv6 unique local addresses |
| `loopback` | 127.0.0.1, ::1 |
| `linkLocal` | 169.254.1.1, fe80::1 |
| `shared` | 100.64.0.0/10 |
| `multicast` | 224.0.0.1, ff02::1 |
| `broadcast` | 255.255.255.255 |
| `documentation` | 192.0.2.1, 2001:db8::1 |
| `unspecified` | 0.0.0.0, :: |
| `reserved` | Other applicable reserved or special-purpose addresses |

- Validate the IP and explicit `lang`, `provider` and `details` options before short-circuiting a special address. Reject unknown or disabled provider IDs even for loopback. Normalize, classify and then check live database capabilities only for public lookups.
- Special addresses return 200, their local classification, `found=false` and null location and network fields. Never open a provider for them. Detailed mode returns an empty `sources` array. This works during cold start, as does plain text.
- A valid address with no matching location returns 200 and `found=false`. Keep the full schema.
- Return 422 when no selected location provider supports the public address family, including an explicit QQWry IPv6 lookup. Skip unsupported providers when a compatible provider exists. Apply the selected provider's own capabilities for an explicit network query.
- Degrade gracefully when a provider fails. A completed geographic lookup with no match is distinct from a failure of every applicable geographic lookup. Expose partial failures in details.

| Condition | HTTP result |
|---|---|
| Valid match or valid miss, including one healthy miss and other failed providers | 200 with geographic `found` semantics |
| Missing ASN or ISP with working geography | 200 with missing network fields null |
| Invalid IP, invalid explicit options, unknown or disabled provider | 400 |
| No support for the requested family among selected providers | 422 |
| Rate limit reached | 429 with appropriate `Retry-After` |
| Compatible location providers all failed or unavailable, even with a working ASN provider | 503 |
| Explicit compatible provider unavailable or failed | 503 |

Return application errors as RFC 7807-style `application/problem+json`. Apply database availability checks to the actual operation. A global database gate must not block health, metadata, plain text, special IP handling or valid explicit provider queries.

## 4. Providers and resolution

| Public provider ID | Configuration key | Default | Family and capability | Source |
|---|---|---|---|---|
| `dbip-city-lite` | `DbIpCityLite` | On | IPv4 and IPv6, MMDB location and coordinates | [DB-IP City Lite](https://db-ip.com/db/download/ip-to-city-lite) |
| `dbip-asn-lite` | `DbIpAsnLite` | On | IPv4 and IPv6, MMDB ASN and organization | [DB-IP ASN Lite](https://db-ip.com/db/download/ip-to-asn-lite) |
| `ip2region` | `Ip2Region` | On | Separate IPv4 and IPv6 XDB files, location and ISP | [ip2region data](https://github.com/lionsoul2014/ip2region/tree/master/data) |
| `qqwry` | `Qqwry` | Off | IPv4 DAT, unstructured location and auxiliary ISP text | [Existing QQWry distribution](https://github.com/metowolf/qqwry.dat/releases) |
| `maxmind-geolite2-city` | `MaxMindGeoLite2City` | Off | IPv4 and IPv6 MMDB location | Operator-supplied file, credentials or download URL |

A disabled provider incurs no downloads or loaded database instances. Do not commit real databases or bundle them in images. Keep local file reading separate from a vendor's distribution or licensing mechanism.

### Resolve geography before rendering names

1. Determine the country or territory independently using DB-IP City, MaxMind City, ip2region, then QQWry. Use only trustworthy codes or verified mappings. Allow configuration overrides. A conflicting country code excludes a record from cross-source geographic completion.
2. Use the selected country code to choose the geographic priority list. Skip disabled, unsupported and unavailable providers. In a country disagreement, keep the chosen country identity consistent with the selected location. Never let the requested display language determine the winner.
3. Ship working defaults. Permit custom global and country-specific priorities. Provider registration order is independent of precedence. The request selects a provider or uses server policy. It cannot supply a priority list.
4. Default to `Merge`. In `Fallback`, take one coherent geographic record from the first valid provider in the applicable order. Do not fill its missing location fields from another provider. The independent country decision guides selection.
5. In `Merge`, preserve the primary record on conflict. Validate country identity, administrative hierarchy and coordinate compatibility separately. Use verified identifiers or unambiguous offline aliases to establish matches. Avoid fuzzy geographic inference.
6. If country and region agree, fill a missing city. If the primary record only identifies the country, import a consistent region and city together from a matching country. If regions conflict or cannot be matched, leave the city missing. Drop both coordinates when compatibility cannot be established.
7. The mode governs geography only. Resolve network data independently even in `Fallback`. Explicit `provider` always overrides multi-provider behavior.
8. Render the selected identity in the requested language. Keep original source records for detailed output. A localized label must never change the selected location, code, provider, coordinates or network data.

| Rule | Highest to lowest default priority |
|---|---|
| Country or territory | DB-IP City, MaxMind City, ip2region, QQWry |
| Mainland China (`CN`) geography | ip2region, DB-IP City, MaxMind City, QQWry |
| Other geography | DB-IP City, MaxMind City, ip2region, QQWry |
| ISP | ip2region, QQWry |
| ASN and organization | DB-IP ASN Lite |

Regression fixtures should include a China record with Jiangsu/Nanjing versus Shandong/Jinan, equivalent Zhejiang/浙江省 labels, incompatible country codes, a country-only hit and an ambiguous administrative level. Assert the same identity in English and Chinese. These are synthetic scenarios, not permanent expected mappings for a public IP.

### Network data and coordinates

- Include DB-IP ASN Lite in default installation, updates and diagnostics. Treat it as an auxiliary network provider.
- Keep `isp`, `asn` and `organization` independent. Never infer the subscriber's ISP from the ASN owner.
- Emit the ASN as a JSON number without an AS prefix. Support the full unsigned 32-bit range.
- Allow independent ISP priority overrides. Respect QQWry's unstructured secondary text and avoid manufacturing organization identity.
- Trim whitespace, map empty values and known provider-specific placeholders to null, including ip2region's `0` and QQWry's `CZ88.NET`. Do not apply provider conventions indiscriminately.
- An ASN, organization or ISP alone never sets geographic `found` to true. A network source can report `found` in diagnostics while the top-level geographic flag is false.
- Preserve original coordinate precision. Require one compatible provider for the pair, latitude in [-90, 90] and longitude in [-180, 180]. Invalid or incomplete pairs yield two nulls. Document approximate accuracy. Decimal precision does not locate a building or individual.
- Omit time zone lookup and the time zone field.
- Leave room for future network providers. Omit VPN, proxy, Tor, hosting and mobile classification in 3.0. Do not infer them from an organization name.

## 5. Offline localization

- Default to English. Operators can set `Localization:DefaultLanguage`.
- Precedence is explicit `lang`, enabled `Accept-Language` negotiation, configured default, then `en`. Honor quality weights and supported language ranges. Header negotiation is on by default and can be disabled. Use `Vary: Accept-Language` when the header affects content.
- First-class languages are English (`en`) and Simplified Chinese (`zh-CN`). Reserve `original` for the explicit source-name mode.
- Accept case-insensitive language tags, map `en-US` to `en` and `zh-Hans` to `zh-CN`. Explicit malformed or unsupported languages return 400. Unsupported header preferences fall through to supported alternatives or the default.
- Ship a local, verified name and alias index with the application. Keep an extension point for a future optional worldwide dictionary such as [GeoNames](https://www.geonames.org/about.html). No mandatory global dictionary download or online translation.
- Cover world continents, countries and territories, Chinese provincial and prefecture-level divisions, municipalities and common aliases. Use available source translations elsewhere. Validate coverage and data rights in B0. Dictionary updates follow application releases.
- For each field independently, prefer the requested language, then English, then the original name, then null. Retain a valid location even if only some names can be translated.
- Preserve standard Chinese administrative suffixes, for example 浙江省 and 杭州市. Use common English forms such as Zhejiang, Hangzhou and Inner Mongolia.
- Put a municipality in both region and city, for example 上海市/上海市 or Shanghai/Shanghai. Keep district and city levels distinct.
- Support `lang=original` without translation. Detailed `sources` always retain source names independently of the top-level display language.
- Original mode uses each winning field's own source name. Mixed languages are valid. Use stable English-first selection for native multilingual labels. Skip display-name standardization but keep placeholder cleaning and contract validation. `original` is a mode, not a language tag to put in `Content-Language`.
- Keep ISP and organization names in their source form. No translation, brand expansion or corporate identity inference.

For example, a selected 南京市 in 江苏省 can become Nanjing in Jiangsu. A conflicting English record for Jinan must never serve as its translation. An explicit provider can use the built-in dictionary without querying another IP database.

## 6. Application architecture

- Retain .NET 10 ASP.NET Core Minimal API, built-in DI, options, logging, rate limiting, health checks and xUnit v3. Keep request handlers thin, `Program.cs` focused on composition and `public partial class Program;` for integration tests.
- Keep one executable project at `src/IPInfo.csproj` for HTTP and CLI, plus `tests/IPInfo.Tests`. Organize by responsibility. No extra deployment process or dynamic plugin loader.
- Refactor incrementally. Reuse validated QQWry parsing, CP936 registration, applicable reader safeguards and Problem Details handling. Preserve parser fixtures for little-endian reads and 24-bit offsets. Rework the DTO, lookup orchestration, provider management, client resolution, pipeline and updater. Retire superseded components as replacements pass tests.
- Separate provider identity, availability and address-family support from location and network capabilities. Separate acquisition and lifecycle management from lookup. Reuse a single provider read per request when XDB or DAT can supply both location and ISP.
- Prefer memory-mapped MMDB, current in-memory QQWry reading and a read-only dictionary. Choose full XDB caching or vector-index caching after measuring both versions, reader thread safety and update peaks in B0.
- No result cache or distributed cache in 3.0. Measure direct lookups before introducing cache complexity.

Suggested directory boundaries inside `src/`:

| Area | Responsibility |
|---|---|
| Configuration, Models | Validated options, internal records, stable HTTP DTOs |
| Endpoints, Middleware, Networking | Routes, errors, trusted client resolution, address classification and rate partitions |
| Providers | DB-IP, ip2region, QQWry and MaxMind adapters, shared MMDB reading |
| Resolution, Localization, Resources | Selection, merge, provenance and offline dictionaries |
| DatabaseManagement | Downloads, validation, metadata, version ownership, reload, rollback |
| HealthChecks, Commands | Readiness, liveness, local IPC and CLI dispatch |

## 7. Database lifecycle and CLI

### Acquisition and scheduling

- Use a .NET `BackgroundService` in the API container. Prefer `HttpClient`, `GZipStream`, `TarReader`, SHA-256, `System.Text.Json`, structured logs and cancellation-aware timers. Remove runtime dependency on shell download and extraction tools.
- Start HTTP promptly. Prefer valid local versions without waiting for remote checks. In the background load or acquire missing files, publishing providers independently as they become ready. Do not fail startup solely because an upstream is unreachable.
- Global and per-provider controls are independent of query enablement. Disabled providers never participate. Automatically managed files and operator-managed fixed paths have different write ownership.
- Separate permission to download from scheduling. Global denial covers all upstream checks and CLI downloads, including forced refresh. Local status and disk reads remain available.

| `DatabaseUpdate.Enabled` | `Automatic` | Startup and periodic network activity | Explicit CLI download |
|---|---|---|---|
| true | true | Only enabled providers with `AutoUpdate=true` | Allowed for managed files |
| true | false | None | Allowed for managed files |
| false | either | None | Denied |

- Check at startup and every 24 hours by default, with a configurable global interval. Download only when necessary. Compare DB-IP UTC month versions. Skip a valid current month. If the new month is unpublished, keep the local copy or try the previous month on a cold start. Use conditional HTTP or upstream version identifiers for XDB, latest release metadata for QQWry and the configured MaxMind mechanism. Fall back to hashing downloaded content when validators are unavailable.
- Limit concurrent updates to two by default. Prioritize location files, isolate failures per file and prevent overlapping writes to the same file.
- Allow per-source URLs, including distinct IPv4/IPv6 XDB URLs and year-month templates. Respect standard proxy environment settings. Use approved upstreams by default. Do not publish secrets or custom download URLs in metadata responses or logs.

| Input | Handling |
|---|---|
| DB-IP City and ASN | Monthly single-file `.mmdb.gz`, decompress directly |
| ip2region | Independent raw `ip2region_v4.xdb` and `ip2region_v6.xdb` |
| QQWry | Raw `qqwry.dat` from the configured release source |
| MaxMind City | Optional operator-managed file or configured archive, extract the expected MMDB from `.tar.gz` |
| Built-in dictionary | Version with the application |

### Validation, activation and recovery

1. Stream into a temporary file on the destination filesystem. Bound download and expansion sizes, timeouts and archive entries. Reject unexpected formats, unsafe paths, truncation and suspicious sizes. Verify upstream checksums against the correct representation when available. Compute local SHA-256 for change detection. Verify format, product, family, version and representative reads using the actual reader. A local hash alone cannot establish origin. Avoid unintentional downgrades and skip identical content.
2. Preload the candidate, safely publish the immutable version and current-version metadata, then atomically switch the live instance. New queries see the replacement. Readers already in progress finish against their original instance before disposal. Serialize activation per file. Test failure and restart between publication steps, including Windows file sharing and Linux behavior.
3. Retain current plus one previous valid version per managed file. On startup, recover from a damaged current version using the last valid predecessor. Log the fallback and schedule repair if allowed. Reclaim superseded managed files only after readers release them. Never overwrite or delete operator-owned files.
4. Retry cold-start failures after approximately 1, 5, 15 and 30 minutes, then hourly. With a usable version, back off for 1, 6 and 12 hours before returning to the ordinary interval. Add jitter, honor `Retry-After`, reduce retries for configuration or authentication failures, suppress repetitive logs and reset counters on success.
5. Warn about stale data and continue using readable versions by default. Allow operator-configured hard expiry. Distinguish publication age, installation time and last successful check. Account for irregular releases and unknown publication dates. A successful check does not make old data new.
6. No external change watcher or reload polling. Application-managed updates, including CLI-triggered updates, activate immediately. Direct file replacement and configuration changes take effect after restart. Replace operator-supplied files safely without modifying a mapped file in place.
7. Store one JSON metadata file per managed physical database, including separate XDB family records. Persist provider, version, current and previous filenames, size, SHA-256, UTC publication and installation times, last check, last successful check and update, ETag if available and consecutive failures. Write metadata safely. Recover what can be validated from disk if metadata is missing or damaged.

### Local management

- Provide a container-local CLI for manual refresh. No public management endpoint.
- The CLI contacts the running API over permission-restricted local IPC. The API owns updates and returns results to the caller. Coordinate scheduled and manual work through the same service. Test named pipes or Unix domain sockets, permissions, cancellation, unavailable server errors and nonzero failure exit codes in B0/B9. Do not fall back to a second independent writer.

```sh
docker exec ipinfo dotnet IPInfo.dll status
docker exec ipinfo dotnet IPInfo.dll update
docker exec ipinfo dotnet IPInfo.dll update --provider dbip-city-lite
docker exec ipinfo dotnet IPInfo.dll update --force
```

`--force` bypasses normal scheduling and freshness checks only. Keep authorization, offline restrictions, fixed-path protection, validation and safe publication. CLI status can report local operational details such as checksums, prior versions, retry state and sanitized failures.

## 8. Configuration and deployment

- Use `mcr.microsoft.com/dotnet/sdk:10.0` for builds and `mcr.microsoft.com/dotnet/aspnet:10.0` for the standard non-root runtime. Keep `src` as Docker build context. Use readiness for the container health probe. A .NET health probe command is a candidate to avoid a curl dependency, subject to container testing.
- Build and publish Linux AMD64 only. No ARM64 or Windows container matrix.
- Use versioned files by provider with metadata pointing to current and previous versions. Distinguish revisions within one publication period by a stable identifier when necessary.
- Default container data root is `/data`. Support a configurable root and independent fixed paths for operator-managed files, including read-only mounts. Do not create backups or metadata next to a read-only external file.
- Use named provider objects, one instance per type. Bind environment overrides by name, for example `IpDatabases__Providers__DbIpAsnLite__Enabled=false`. Configure resolution priorities separately.
- Ship a minimal `compose.yaml`, a complete `compose.example.yaml` and an optional `.env.example`. The default stack needs no populated environment file. Keep the host data directory writable by the non-root container user. Distinguish access to the ACR image from key-free data downloads.
- Use Compose for deployment. Remove the VM deployment script. Document directory creation, permissions, image access, launch, health verification and local image builds in English.

Illustrative managed storage, with optional and disabled directories omitted:

```text
/data/
  dbip-city-lite/
    2026-11.mmdb
    2026-12.mmdb
    metadata.json
  dbip-asn-lite/
    2026-12.mmdb
    metadata.json
  ip2region/
    ipv4/
      20261217-e56f78ab.xdb
      metadata.json
    ipv6/
      20261217-a12b34cd.xdb
      metadata.json
```

### Configuration model

The following example consolidates the agreed behavior. Option names shown as design examples should be frozen with binding tests in B1. Do not infer new operational requirements from example paths, dates or tunable values.

```json
{
  "IpDatabases": {
    "DataDirectory": "/data",
    "Providers": {
      "DbIpCityLite": { "Enabled": true, "AutoUpdate": true },
      "DbIpAsnLite": { "Enabled": true, "AutoUpdate": true },
      "Ip2Region": { "Enabled": true, "AutoUpdate": true },
      "Qqwry": { "Enabled": false, "AutoUpdate": false },
      "MaxMindGeoLite2City": { "Enabled": false, "AutoUpdate": false }
    }
  },
  "DatabaseUpdate": {
    "Enabled": true,
    "Automatic": true,
    "DefaultIntervalHours": 24,
    "MaxConcurrentUpdates": 2,
    "MaxAgeDays": null
  },
  "Resolution": {
    "Mode": "Merge",
    "DefaultPriority": ["dbip-city-lite", "maxmind-geolite2-city", "ip2region", "qqwry"],
    "CountryOverrides": {
      "CN": ["ip2region", "dbip-city-lite", "maxmind-geolite2-city", "qqwry"]
    },
    "CountryCodePriority": ["dbip-city-lite", "maxmind-geolite2-city", "ip2region", "qqwry"],
    "IspPriority": ["ip2region", "qqwry"]
  },
  "Localization": {
    "DefaultLanguage": "en",
    "UseAcceptLanguageHeader": true
  },
  "HealthChecks": {
    "RequiredProviders": [],
    "RequiredIpVersions": []
  },
  "ForwardedHeaders": {
    "Mode": "Trusted",
    "KnownProxies": [],
    "KnownNetworks": []
  },
  "RateLimiting": {
    "Enabled": true,
    "PerIpPerSecond": 10,
    "GlobalPerSecond": 100,
    "IPv6PrefixLength": 64
  },
  "QueryLogging": {
    "Enabled": false,
    "IncludeClientIp": false,
    "IncludeQueryIp": true,
    "IncludeLocation": false,
    "IncludeUserAgent": false
  }
}
```

Validate configuration by consequence. Emit clear, sanitized messages with the affected option key.

| Behavior | Examples |
|---|---|
| Reject startup | No enabled location provider, unknown enabled provider, conflicting writable paths, invalid trusted proxy/CIDR, unsafe limit configuration or malformed update permission switches |
| Warn and recover | Unsupported default language → English, invalid update interval → 24 hours, invalid concurrency → 2 |
| Start and report actual state | Missing files, corrupt current version, unreachable download host or temporary update failure. Recover locally and retry only as permitted |

## 9. Health, operations and privacy

- Liveness follows process availability. Default readiness requires at least one usable location database. Allow additional required provider IDs and IP families. Evaluate XDB IPv4 and IPv6 independently. Per-request compatibility still determines 422 or 503 even if overall readiness is 200.
- Health responses use simple JSON such as `{"status":"Degraded"}`. Return 200 Healthy when all configured sources work, 200 Degraded for partial availability meeting requirements, and 503 Unhealthy when readiness conditions fail. Liveness stays independent.
- `GET /db-info` returns HTTP 200 with overall `status` and a `databases` array even when all databases are unavailable. Include one entry per enabled physical file with provider, type, supported IP versions, availability, version, size, automatic update state, stale flag, UTC publication, installation and check times, public source, applicable license and attribution. Use null for unknown metadata. Exclude physical paths, private mirrors, signed URLs, credentials, internal configuration and exceptions.
- Centralize caller resolution for all endpoints, logs and limits. `Disabled` uses the peer address. Default `Trusted` accepts forwarded entries only from configured proxy IPs or CIDRs. Walk from right to left up to the configured forwarding limit, stopping at the first untrusted source. With no trusted external peers, ignore external forwarded claims. Explicit `TrustAll` retains the old leftmost behavior for isolated deployments with sanitized headers. Avoid processing the same chain twice.
- Use configurable, disableable built-in fixed windows. Default to 10 requests per client and 100 globally per second. Exempt liveness and readiness. Count plain text, database info and detailed lookups as ordinary requests. Return 429 with Problem Details and retry guidance.
- Partition by normalized IPv4 address or configurable IPv6 prefix, default /64. A /128 selects individual addresses. Prefix grouping affects only the limiter.
- Disable detailed success logs by default. Allow independent inclusion of caller, target, location and user agent. Check framework request logging for IP leakage through route paths. Avoid secrets and full payloads. Keep operational startup, transition, failure and recovery logs.
- Use built-in readable console logs in Development and JSON console logs in Production and Docker. Delegate retention and rotation to the host.
- Instrument lookups, latency, database state, update failures and rejections with .NET Metrics. Avoid unbounded tags such as addresses. No public metrics endpoint or mandatory telemetry service.

Readiness examples:

| Working databases | Default readiness | Request consequence |
|---|---|---|
| All enabled files | Healthy | Normal lookup |
| DB-IP City only, other configured sources down | Degraded | Both families can use DB-IP City |
| ip2region IPv4 only, configured IPv6 file down | Degraded | IPv4 available, compatible but unavailable IPv6 yields 503 |
| Only QQWry enabled and healthy | Healthy | Public IPv6 unsupported, 422 |
| Only ASN still working or no files loaded | Unhealthy | Normal public location query yields 503. Plain text, special addresses and metadata remain accessible |

## 10. Verification and performance

- Require deterministic xUnit v3 unit and integration suites plus separate opt-in real-data checks. Use generated fixtures, fake upstream responses, controlled clocks and `WebApplicationFactory<Program>`. Keep normal CI independent of vendor availability. Never commit live databases, credentials, downloaded data or deployment state.
- Establish a reproducible baseline before treating proposed performance values as release gates. Record hardware, container limits, runtime, dataset versions, workload distribution, concurrency, warmup, duration, errors and measurement method. Disable rate limiting and query logs for throughput testing. Exclude public network latency.

| Proposed measurement | Initial target |
|---|---|
| Reference host | Linux AMD64, 2 vCPU, 2 GB RAM, all four default files |
| Steady-state latency | P95 ≤ 10 ms, P99 ≤ 30 ms |
| Standard lookup throughput | ≥ 1,000 requests/second |
| Steady-state container memory | ≤ 512 MiB |
| Readiness with existing valid files | ≤ 10 seconds |
| Concurrent activation | Zero lookup failures attributable to switching |
| Sustained operation | No continuing abnormal memory growth |

Compare random and repeated targets, IPv4 and IPv6, plain standard and detailed JSON, English and Chinese, normal operation and update peaks. Measure mapped pages, container memory and managed allocations separately where possible. Report cold-start downloads separately from local-file startup.

### Verification commands for implementation batches

Run applicable checks from the repository root in PowerShell. Additional focused tests and observations belong in the batch record.

```powershell
dotnet build src\IPInfo.csproj
dotnet test tests\IPInfo.Tests\IPInfo.Tests.csproj
docker build -f src\Dockerfile src
docker compose config
```

For endpoint changes, run the application against suitable fixtures or authorized local data. Exercise self lookup, explicit IPv4 and IPv6, plain text, detailed and single-provider queries, both languages, invalid parameters, special addresses, metadata and both health endpoints. Verify status, headers, content type and schema. For Docker changes, test the non-root image, empty and populated volumes, read-only externally managed inputs, offline restart and readiness probes.

## 11. Delivery and release

- Use only the existing ACR repository `ediwang.azurecr.io/ipinfo`. No additional public registry or assumption of anonymous pull access.
- Separate development and official release channels. Pin the default Compose image to `ediwang.azurecr.io/ipinfo:3`. Before changing `latest`, preserve an identifiable 2.x rollback tag and communicate breaking changes in release notes.
- Maintain English documentation only. Cover quick start, API, configuration, database sources and attribution, manual and offline deployment, operations and architecture. No parallel translated README or migration guide.
- Use the independent `codex/ipinfo-3.0` branch. Keep the plan commit and each implementation batch separate. Run checks, record changes and limitations, commit the scoped work, request owner acceptance and wait for explicit authorization before starting the next batch. No automatic merge, push, tag, registry publication or production rollout as part of planning.
- B0 precedes production changes. Use isolated, disposable experiments and record evidence. If evidence undermines an approved decision, report the impact for owner resolution before implementing a substitute.

| GitHub Actions trigger | Intended behavior after workflow approval |
|---|---|
| Pull request | Restore, build, test and build the AMD64 Docker image without publishing |
| Push to `master` | Validate and publish development `edge` and commit-specific `sha-…` tags |
| Preview tag such as `v3.0.0-preview.1` | Publish the corresponding preview tag only |
| Approved stable tag such as `v3.0.0` | Validate and publish `3.0.0`, `3.0`, `3` and `latest` for the release |
| Manual validation | Optional real-data suite separate from ordinary CI |

The baseline workflow publishes `latest` on pushes to `master`. Keep development isolated until replacement triggers have been reviewed. Release actions require separate owner authorization.

## 12. Batch acceptance and progress

**Authorized scope** — B0 only. Keep production code and deployment files unchanged. Report results and stop before B1.

### B0 evidence checklist

- Load current City and ASN Lite data through the existing reader. Verify database types, field coverage, locale availability, both families, compression and checksum scope. Record exact file versions and reproducible samples.
- Evaluate the C# XDB client for compatibility, file versions, IPv4/IPv6 sizes, concurrent reads, caching and disposal. Compare both cache modes with all default files loaded.
- Compare representative known-location residential, carrier, enterprise and hosting addresses across regions. Report missing fields and provider conflicts separately from verified accuracy. Separate anycast examples from ground truth.
- Identify authorized sources for the built-in country, continent and China administrative dictionary. Measure coverage, aliases, duplicate names and subdivision-code mapping. Verify data attribution, redistribution and automated acquisition terms for every provider.
- Exercise Windows and Linux version publication, reader draining, recovery from interrupted activation, local IPC permissions and communication in a non-root Linux container.
- Record memory peaks, baseline latency, unresolved risks and recommended reader choices. Keep test data outside tracked files. B0 is complete only after reporting evidence and resolving any blockers with the owner.

### Implementation sequence

Each row defines scope and minimum acceptance evidence. Keep later features out of earlier batches unless the owner approves a sequence change. Preserve a buildable, testable state at each checkpoint.

| Batch | Deliverable | Acceptance evidence | Progress |
|---|---|---|---|
| B0 | Technical feasibility and risks | Evidence checklist above, licenses and open risks reviewed, no production changes | Pending |
| B1 | Configuration, core DTOs, capability interfaces and DI | Named overrides, startup validation and defaults tested. Cases with no enabled location provider or invalid paths covered | Pending |
| B2 | City and ASN MMDB, both XDB families, QQWry and optional MaxMind | Fixture reads, family support, invalid files, placeholders and safe disposal tested | Pending |
| B3 | IP parsing, normalization, classification and caller identification | Both families, mapped addresses, special ranges, exceptions and proxy chains covered | Pending |
| B4 | Geographic and network resolution | Priority overrides, both modes, hierarchy conflict, coordinate invalidation, ASN-only explicit lookup and provenance tested | Pending |
| B5 | Offline localization | Dictionary rights and coverage recorded. Language negotiation, original mode, fallbacks and stable identity tested | Pending |
| B6 | 3.0 routes, DTOs, diagnostics, errors and OpenAPI | Assert all 16 fields, nulls, four detailed additions, option combinations, response headers and plain text | Pending |
| B7 | Native acquisition and scheduling | Fake HTTP tests for monthly fallback, conditional requests, gzip, tar, checksum, retries, concurrency and zero-network mode | Pending |
| B8 | Version storage, metadata, activation, rollback and retirement of polling | Concurrent swaps, damaged file, interrupted publish, lost metadata, previous-version recovery and restart-only manual replacement tested | Pending |
| B9 | CLI and local IPC | Status, targeted and forced updates, mutual exclusion, unavailable IPC and offline denial tested | Pending |
| B10 | Operational pipeline | Readiness matrix, public metadata, trust modes, limits, privacy, structured logs and metrics verified | Pending |
| B11 | Docker and Compose, removal of obsolete scripts | AMD64 non-root build, first boot, existing volume, manual mount, no old updater dependency and readiness verified | Pending |
| B12 | Integrated validation and performance | Deterministic suite, real-data suite, soak, concurrency, failure injection and performance report | Pending |
| B13 | English docs, version, CI and release preparation | Configuration examples, licenses, README, updated repository guidance, Compose pin and trigger/tag behavior reviewed without publication | Pending |
| B14 | Final acceptance and release candidate review | Full regression results, known limitations, release checks and explicit owner sign-off before release | Pending |

### Record for every batch

Maintain a concise technical record for each batch. Keep current facts and outstanding issues, without conversation transcripts or superseded alternatives. Include scope and exclusions, changed files, automated commands and results, manual checks and observed behavior, remaining risks, rollback method, commit reference, owner acceptance and authorization for the next batch. Record a commit reference in the subsequent progress update to avoid a self-referential commit hash. A passing test run alone does not authorize the next batch.

_No batch records yet._
