# IPInfo 3.0 implementation plan

**Current work** — B0 through B13 accepted. B14 verification is complete and awaiting owner sign-off on `codex/ipinfo-3.0`.

**Baseline** — IPInfo 2.1.0 at `8fef004` on `master`. This is the target design for 3.0. Project version and publication workflow changes remain in B13.

## Start here

This document defines the target behavior and the work remaining. Read the repository instructions in `AGENTS.md`, check `git status --short --branch` and the latest commits, then consult the progress table in section 12. Continue only the authorized batch. Preserve unrelated changes. Use PowerShell on Windows and .NET 10. Keep experiments and downloaded files outside the checkout. Use the existing .NET stack for production components.

The current application lives in `src`. Inspect `Program.cs`, `Endpoints/IpInfoEndpoints.cs`, `Models/IpLookupResponse.cs`, `Configuration/IpInfoOptions.cs`, `Services/IpLookupService.cs` and `Services/IpDatabaseProviderCollection.cs` for the existing contracts and wiring. File loading and update behavior live under `src/Providers`, `src/Services` and `src/DatabaseManagement`. Deployment starts at `compose.yaml`, `src/Dockerfile` and `.github/workflows/api-docker-image.yml`. Use `tests/IPInfo.Tests` for regression coverage. Some repository guidance describes 2.x behavior that 3.0 deliberately replaces, including route payloads, address support, proxy trust, readiness and reloads. Follow the 3.0 requirements for those changes.

Examples illustrate contracts. Treat measurements and package choices as provisional until verified. Update the current state and remaining work in place so a new contributor can resume from this file alone.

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
- Enable DB-IP City Lite, DB-IP ASN Lite and ip2region by default. Keep QQWry optional and disabled by default. The default data sources require no account or license key.
- Keep the existing `MaxMind.GeoIP2` .NET reader for compatible MMDB files. Use this library solely for the two DB-IP editions. Do not register any other MMDB data source.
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

A disabled provider incurs no downloads or loaded database instances. Do not commit real databases or bundle them in images. Keep local file reading separate from a vendor's distribution or licensing mechanism.

### Resolve geography before rendering names

1. Determine the country or territory independently using DB-IP City, ip2region, then QQWry. Use only trustworthy codes or verified mappings. Allow configuration overrides. A conflicting country code excludes a record from cross-source geographic completion.
2. Use the selected country code to choose the geographic priority list. Skip disabled, unsupported and unavailable providers. In a country disagreement, keep the chosen country identity consistent with the selected location. Never let the requested display language determine the winner.
3. Ship working defaults. Permit custom global and country-specific priorities. Provider registration order is independent of precedence. The request selects a provider or uses server policy. It cannot supply a priority list.
4. Default to `Merge`. In `Fallback`, take one coherent geographic record from the first valid provider in the applicable order. Do not fill its missing location fields from another provider. The independent country decision guides selection.
5. In `Merge`, preserve the primary record on conflict. Validate country identity, administrative hierarchy and coordinate compatibility separately. Use verified identifiers or unambiguous offline aliases to establish matches. Avoid fuzzy geographic inference.
6. If country and region agree, fill a missing city. If the primary record only identifies the country, import a consistent region and city together from a matching country. If regions conflict or cannot be matched, leave the city missing. Drop both coordinates when compatibility cannot be established.
7. The mode governs geography only. Resolve network data independently even in `Fallback`. Explicit `provider` always overrides multi-provider behavior.
8. Render the selected identity in the requested language. Keep original source records for detailed output. A localized label must never change the selected location, code, provider, coordinates or network data.

| Rule | Highest to lowest default priority |
|---|---|
| Country or territory | DB-IP City, ip2region, QQWry |
| Mainland China (`CN`) geography | ip2region, DB-IP City, QQWry |
| Other geography | DB-IP City, ip2region, QQWry |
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
- Prefer memory-mapped MMDB, current in-memory QQWry reading and a read-only dictionary. Use Content caching for both XDB families based on B0.
- No result cache or distributed cache in 3.0. Measure direct lookups before introducing cache complexity.

Suggested directory boundaries inside `src/`:

| Area | Responsibility |
|---|---|
| Configuration, Models | Validated options, internal records, stable HTTP DTOs |
| Endpoints, Middleware, Networking | Routes, errors, trusted client resolution, address classification and rate partitions |
| Providers | DB-IP, ip2region, and QQWry adapters, shared MMDB reading |
| Resolution, Localization, Resources | Selection, merge, provenance and offline dictionaries |
| DatabaseManagement | Downloads, validation, metadata, version ownership, reload, rollback |
| HealthChecks, Commands | Readiness, liveness, local IPC and CLI dispatch |

## 7. Database lifecycle and CLI

### Acquisition and scheduling

- Use a .NET `BackgroundService` in the API container. Prefer `HttpClient`, `GZipStream`, SHA-256, `System.Text.Json`, structured logs and cancellation-aware timers. Remove runtime dependency on shell download and extraction tools.
- Start HTTP promptly. Prefer valid local versions without waiting for remote checks. In the background load or acquire missing files, publishing providers independently as they become ready. Do not fail startup solely because an upstream is unreachable.
- Global and per-provider controls are independent of query enablement. Disabled providers never participate. Automatically managed files and operator-managed fixed paths have different write ownership.
- Separate permission to download from scheduling. Global denial covers all upstream checks and CLI downloads, including forced refresh. Local status and disk reads remain available.

| `DatabaseUpdate.Enabled` | `Automatic` | Startup and periodic network activity | Explicit CLI download |
|---|---|---|---|
| true | true | Only enabled providers with `AutoUpdate=true` | Allowed for managed files |
| true | false | None | Allowed for managed files |
| false | either | None | Denied |

- Check at startup and every 24 hours by default, with a configurable global interval. Download only when necessary. Compare DB-IP UTC month versions. Skip a valid current month. If the new month is unpublished, keep the local copy or try the previous month on a cold start. Use conditional HTTP or upstream version identifiers for XDB, and latest release metadata for QQWry. Fall back to hashing downloaded content when validators are unavailable.
- Limit concurrent updates to two by default. Prioritize location files, isolate failures per file and prevent overlapping writes to the same file.
- Allow per-source URLs, including distinct IPv4/IPv6 XDB URLs and year-month templates. Respect standard proxy environment settings. Use approved upstreams by default. Do not publish secrets or custom download URLs in metadata responses or logs.

| Input | Handling |
|---|---|
| DB-IP City and ASN | Monthly single-file `.mmdb.gz`, decompress directly |
| ip2region | Independent raw `ip2region_v4.xdb` and `ip2region_v6.xdb` |
| QQWry | Raw `qqwry.dat` from the configured release source |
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

- Use `mcr.microsoft.com/dotnet/sdk:10.0` for builds and `mcr.microsoft.com/dotnet/aspnet:10.0` for the standard non-root runtime. Keep `src` as Docker build context. Use readiness for the container health probe. Run the built-in `dotnet IPInfo.dll healthcheck` command against the loopback readiness endpoint.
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

The example shows the configuration contract. Defaults are provided by the options classes in `src/Configuration`. Optional single-file provider keys are `Path` and `DownloadUrl`. For ip2region use `IPv4Path`, `IPv6Path`, `IPv4DownloadUrl` and `IPv6DownloadUrl`. Fixed paths are operator-managed. Optional `DatabaseUpdate:StaleWarningDays` and `MaxAgeDays` accept positive days. `ForwardedHeaders:ForwardLimit` defaults to 5. Bindings for future features precede their runtime integration, as tracked in section 12.

```json
{
  "IpDatabases": {
    "DataDirectory": "/data",
    "Providers": {
      "DbIpCityLite": { "Enabled": true, "AutoUpdate": true },
      "DbIpAsnLite": { "Enabled": true, "AutoUpdate": true },
      "Ip2Region": { "Enabled": true, "AutoUpdate": true },
      "Qqwry": { "Enabled": false, "AutoUpdate": false }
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
    "DefaultPriority": ["dbip-city-lite", "ip2region", "qqwry"],
    "CountryOverrides": {
      "CN": ["ip2region", "dbip-city-lite", "qqwry"]
    },
    "CountryCodePriority": ["dbip-city-lite", "ip2region", "qqwry"],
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

Compare random and repeated targets, IPv4 and IPv6, standard and detailed JSON, English and Chinese, normal operation and update peaks. Measure mapped pages, container memory and managed allocations separately where possible. Report cold-start downloads separately from local-file startup.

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
| Push or pull request | Build, test and build the local AMD64 development image without publishing |
| Manual release on `master` | After verification and environment approval, publish the project version and major tag |
| Preview or stable tag | No automatic publication |
| Manual validation | Optional real-data suite separate from ordinary CI |

The B13 workflow leaves `latest` unchanged. Its separately authorized
promotion requires a verified 2.x rollback tag and release notes. The baseline
workflow on `master` still publishes `latest` until the changes are merged.
Release actions require separate owner authorization.

## 12. Batch acceptance and progress

**Authorized scope** — B13 accepted. B14 review is complete. Owner sign-off and separate publication authorization remain outstanding.

### B0 evidence checklist

- Load current City and ASN Lite data through the existing reader. Verify database types, field coverage, locale availability, both families, compression and checksum scope. Record exact file versions and reproducible samples.
- Evaluate the C# XDB client for compatibility, file versions, IPv4/IPv6 sizes, concurrent reads, caching and disposal. Compare both cache modes with all default files loaded.
- Compare representative known-location residential, carrier, enterprise and hosting addresses across regions. Report missing fields and provider conflicts separately from verified accuracy. Separate anycast examples from ground truth.
- Identify authorized sources for the built-in country, continent and China administrative dictionary. Measure coverage, aliases, duplicate names and subdivision-code mapping. Verify data attribution, redistribution and automated acquisition terms for every provider.
- Exercise Windows and Linux version publication, reader draining, recovery from interrupted activation, local IPC permissions and communication in a non-root Linux container.
- Record memory peaks, baseline latency, unresolved risks and recommended reader choices. Keep test data outside tracked files. Flag unresolved source conditions for owner review.

### Implementation sequence

Each row defines scope and minimum acceptance evidence. Keep later features out of earlier batches unless the owner approves a sequence change. Preserve a buildable, testable state at each checkpoint.

| Batch | Deliverable | Acceptance evidence | Progress |
|---|---|---|---|
| B0 | Technical feasibility and risks | See B0 technical results and outstanding source conditions below | Accepted |
| B1 | Configuration, core DTOs, capability interfaces and DI | Named overrides, startup validation and defaults tested. Cases with no enabled location provider or invalid paths covered | Accepted |
| B2 | City and ASN MMDB, both XDB families, and QQWry | Fixture reads, family support, invalid files, placeholders and safe disposal tested | Accepted |
| B3 | IP parsing, normalization, classification and caller identification | Both families, mapped addresses, special ranges, exceptions and proxy chains covered | Accepted |
| B4 | Geographic and network resolution | Priority overrides, both modes, hierarchy conflict, coordinate invalidation, ASN-only explicit lookup and provenance tested | Accepted |
| B5 | Offline localization | Dictionary rights and coverage recorded. Language negotiation, original mode, fallbacks and stable identity tested | Accepted |
| B6 | 3.0 routes, DTOs, diagnostics, errors and OpenAPI | Assert all 16 fields, nulls, four detailed additions, option combinations, response headers and plain text | Accepted |
| B7 | Native acquisition and scheduling | Fake HTTP tests for monthly fallback, conditional requests, gzip, checksum, retries, concurrency and zero-network mode | Accepted |
| B8 | Version storage, metadata, activation, rollback and retirement of polling | Concurrent swaps, damaged file, interrupted publish, lost metadata, previous-version recovery and restart-only manual replacement tested | Accepted |
| B9 | CLI and local IPC | Status, targeted and forced updates, mutual exclusion, unavailable IPC and offline denial tested | Accepted |
| B10 | Operational pipeline | Readiness matrix, public metadata, trust modes, limits, privacy, structured logs and metrics verified | Accepted |
| B11 | Docker and Compose, removal of obsolete scripts | AMD64 non-root build, first boot, existing volume, manual mount, no old updater dependency and readiness verified | Accepted |
| B12 | Integrated validation and performance | Deterministic suite, real-data suite, soak, concurrency, failure injection and performance report | Accepted |
| B13 | English docs, version, CI and release preparation | Configuration examples, licenses, README, updated repository guidance, Compose pin and trigger/tag behavior reviewed without publication | Accepted |
| B14 | Final acceptance and release candidate review | Full regression results, known limitations, release checks and explicit owner sign-off before release | Awaiting acceptance |

### Record for every batch

Maintain a concise technical record for each batch. Keep current facts and outstanding issues. Include scope and exclusions, changed files, automated commands and results, manual checks and observed behavior, remaining risks, rollback method, commit reference, owner acceptance and authorization for the next batch. Record a commit reference in the subsequent progress update to avoid a self-referential commit hash. A passing test run alone does not authorize the next batch.

### B14 release candidate review

- **Scope** — B13 implementation `24db688` accepted in `de9957e`.
  Reconciled the trigger table with the accepted manual release workflow and
  added the architecture overview to README. No runtime behavior changed.
- **Regression** — Windows Debug and Release builds passed without warnings
  or errors. Both test runs passed 386/386. Linux AMD64 Release passed 386/386
  as UID 1654 in the .NET 10 SDK container. The SDK reported a workload
  verification warning before restore, and the tests completed successfully.
  The current NuGet sources reported no vulnerable application packages,
  including transitive dependencies.
- **Container checks** — The AMD64 image built from `src`; both Compose files
  validated. The image ran as UID 1654. With downloads disabled and no files,
  liveness, metadata, plain text, special lookup and OpenAPI returned 200,
  while readiness and a public lookup returned 503. Read-only synthetic XDB
  fixtures made readiness pass and returned the expected IPv4 and IPv6
  single-provider detailed results.
- **Release checks** — Project and OpenAPI versions both equal 3.0.0.
  Compose defaults to `ediwang.azurecr.io/ipinfo:3`. The branch diff passed
  whitespace checks. No tracked database or certificate files matched the
  checked extensions, and a private-key marker search returned no matches.
  Relative Markdown links resolved. CI has no push step. The manual
  release workflow targets `master` and version/major tags only. GitHub
  execution, environment protection, ACR access and publication remain untested.
- **Limitations** — The accepted [B12 report](tests/Validation/REPORT.md)
  supplies real-data, load and activation evidence. The long load was not
  repeated for this documentation/version-only change. Windows-hosted bind
  mounts exceeded the proposed startup target. Review ip2region data rights
  and optional QQWry rights before enabling distribution or automated
  retrieval. Confirm applicable DB-IP attribution and download terms.
  These source conditions remain release decisions for the owner.
- **Release and rollback** — No merge, push, tag, registry publication or
  deployment was performed. Before any separately authorized `latest`
  promotion, preserve and verify the 2.x rollback digest and tag. Keep the
  managed data root intact when rolling back. See [RELEASE_NOTES.md](RELEASE_NOTES.md).
  B14 owner sign-off remains pending.

### B13 implementation and verification

- **Scope** — B12 accepted in `baa328f`. Set the project version to 3.0.0.
  Updated README and repository guidance, added database terms and release
  notes, and retained the minimal and full Compose examples with the `:3` pin.
  The README records the Windows-hosted bind mount startup caveat from B12.
- **Channels** — Push and pull request CI builds and tests, validates both
  Compose files and builds a local SHA-tagged development image. It has no
  registry login or push. The manual release workflow accepts only `master`,
  reruns verification and uses the `registry-release` environment before
  publishing version and major tags to the existing ACR repository. It leaves
  `latest` unchanged. Configure environment reviewers and credentials before
  release. A separate authorized cutover must preserve and verify a 2.x
  rollback tag before changing `latest`.
- **Verification** — Release build passed with zero warnings or errors.
  Release tests passed 386/386. Both Compose configurations validated.
  The Linux AMD64 image built from `src` and the MSBuild version was 3.0.0.
  Reviewed workflow triggers, conditions and tags locally. GitHub execution,
  environment protection and registry access were not tested.
- **Limitations and rollback** — Dataset rights remain subject to the B0
  release conditions and the new data license reference. No image was
  published and no deployment was changed. Revert the B13 implementation
  commit to restore the prior version and workflow. Accepted implementation
  `24db688`. B14 authorized.

### B12 implementation and verification

- **Scope** — Plan revision `01cdaa6`. B11 implementation `197f1bf` accepted. See the [validation report](tests/Validation/REPORT.md) for the complete workload, input hashes, commands, measurements and limits. `tests/Validation/Run.ps1`, `Activation.ps1` and file-based `Probe.cs` are opt-in tools, separate from ordinary CI and the shipping image. README.md links to the report. No application or deployment changes.
- **Verification** — `dotnet build src/IPInfo.csproj` passed without warnings or errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 386/386 in Windows Debug and Release. The complete Linux AMD64 Release suite passed 386/386. Built the Docker image from src. Checked four authentic snapshots against B0 hashes, twelve pairs of standard and detailed responses, 16 timed HTTP cases and a five-minute mixed run. Also ran the wrapper end to end with shortened matrix and soak times and the full concurrent activation test.
- **Results** — Linux AMD64 with 2 CPUs and 2 GiB, managed files on a Docker volume. Empty local-mirror startup took 0.82 s to readiness and 1.23 s to all four files. Existing-volume readiness took 0.72 s. Standard throughput averaged 49,318 requests/s. Worst case P95/P99 across the matrix was 0.49/1.54 ms. Five-minute load completed 15,060,851 requests without HTTP errors. Median cgroup usage was 106.39 MiB. Activation peaked at 380.94 MiB. Twelve successful file switches and six rejected candidates produced no observed lookup failures. A separate damaged-file restart verified family-specific fallback and repair.
- **Limitations** — Read-only fixed files on a Docker volume took 0.63 s to readiness. Docker Desktop with a Windows-hosted directory took 12.36 s idle and 22.60 s with other activity, exceeding the proposed 10 s reference. Do not extrapolate to native Linux bind mounts. Retain this as a deployment caveat for B13. The baseline excludes public-network transfer, a reverse proxy, QQWry throughput and long-duration stability claims. Real files and generated results stay outside Git.
- **Rollback** — Revert the B12 validation commit to remove the lab and report. No runtime or storage rollback is required. Accepted implementation `c28f73f`. B13 authorized. No publication or deployment authorized.

### B11 implementation and verification

- **Scope** — Plan revision `74edb0d`. B10 implementation `8696ed0` accepted. The minimal `compose.yaml` selects Linux AMD64 and defaults to `ediwang.azurecr.io/ipinfo:3`. `compose.example.yaml` is an independent full example. `.env.example` is optional. See README.md for ACR access, local builds, mount permissions, startup and offline operation. The default stack loads City, ASN and both XDB families. QQWry is opt-in. Removed both obsolete shell scripts and their deployment instructions. No legacy file migration runs.
- **Runtime** — `src/Dockerfile` uses the .NET 10 SDK and ASP.NET runtime with a writable /data directory for UID 1654 and no extra package installation. Prepare the bind mount before Compose startup. The image runs `src/Commands/ReadinessProbe.cs` before CLI or web host construction. It requests /health/ready on loopback port 8080 without proxies or redirects. HTTP 200 passes, including Degraded. Keep the internal port unchanged. Use Docker with HEALTHCHECK start-interval support.
- **Automated verification** — `dotnet build src/IPInfo.csproj` passed without warnings or errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 386/386 in Debug and Release. The Linux AMD64 non-root runtime passed all 386 Release tests with the test manifest adjusted for Linux. Includes probe success, redirect, failure, timeout and connection tests. Built the image from src and validated both Compose files with and without the example environment file.
- **Manual verification** — Launched isolated Compose projects with a local image, no external networking and generated data. A loopback mirror populated four managed files and metadata records from an empty mount. Docker can show healthy before all downloads finish. Confirmed all four files with CLI status. A separate legacy root DAT remained unchanged. Recreating the container with downloads disabled preserved all four hashes. Five fixed files loaded from a read-only input mount with no writes to the data directory. Verified the image user, CA bundle, absence of curl, legacy updater and development settings, and a writable new Docker volume. With no data and downloads disabled the probe exited 1 and Docker reported unhealthy with shortened test intervals.
- **Limitations and rollback** — No registry pull, publication, actual publisher access or production rollout. Use the documented local image override before the 3.x tag is published. B13 owns versioning and workflow changes. To roll back, stop the stack, preserve the data root, rebuild accepted commit `8696ed0` and restore its matching Compose settings with an explicit local image. Accepted implementation `197f1bf`.

### B10 implementation and verification

- **Scope** — Plan revision `8854972`. B9 implementation `95be101` accepted. `src/Services/DatabaseStatus.cs` provides the shared readiness and public metadata model. `IpDatabaseHealthCheck.cs`, `OperationalPipeline.cs`, `Program.cs` and `IpInfoEndpoints.cs` implement section 9. Both probes return JSON and bypass limits. The metadata report returns 200 regardless of database availability. Ordinary request limits still apply. Each required provider must have all its files available. Required IP families can be served by any enabled location provider. Unknown publication dates and data licenses stay null. The report uses only public catalog links.
- **Limits and diagnostics** — Resolve the peer once before rate limiting. Combine a global fixed window with per-client partitions for lookup, plain and metadata routes. Group IPv6 by /64 unless configured otherwise. `OperationMetrics.cs` uses the IPInfo meter and opt-in success logs. Suppress framework request URL logs and deduplicate failures and recovery by address family. See README.md for flags, metrics and response examples. Updated AGENTS.md and embedded OpenAPI 3.1.
- **Automated verification** — `dotnet build src/IPInfo.csproj` passed without warnings or errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 380/380 in both Debug and Release. All 380 Release tests also passed in the non-root Linux AMD64 runtime with external networking disabled and a test-only content root manifest for Linux. `OperationsTests.cs` covers the readiness matrix, private metadata, invalid stored versions, independent query logging flags, meter instruments, cross-client quotas, prefix lengths and probe exemptions. Docker build from src and `docker compose config -q` passed.
- **Manual verification** — Isolated container with local generated QQWry data and automatic framework forwarding requested. Trusted resolution stopped at the first untrusted peer. Empty storage returned live 200 and ready 503. CLI installation brought readiness to Degraded 200, and /, /ip/plain and /ip/8.8.8.8 returned 200. The five-entry report excluded private mirror details. JSON console logs showed failure and recovery without the sample IPs, user agent or mirror token. A second run with five read-only fixtures returned Healthy. Independent validators checked the served OpenAPI document and actual responses from both probes, database info and an explicit IP lookup.
- **Limitations and rollback** — The read-only Windows bind mount needed connection retries during Linux container startup. Measure startup separately in B12 before drawing performance conclusions. Tests used generated files without an external publisher or production deployment. Rebuild accepted B9 commit `95be101` to restore prior HTTP behavior. Data formats are unchanged. Accepted implementation `8696ed0`.

### B9 implementation and verification

- **Scope** — Plan revision `7afde56`. `src/Program.cs` dispatches CLI commands before constructing the host. `src/Commands/` implements argument validation, bounded messages, a same-user named pipe and server-side execution. No HTTP route or independent updater was added. See README.md for exact invocations, JSON output and exit codes. Server and client use the same application directory, OS user and optional `IPINFO_INSTANCE`. Use separate instance names and data roots for multiple services under one account and directory.
- **Behavior** — Status reports each enabled file, including fixed paths, without exposing paths or URLs. Updates select all managed files or one enabled provider. ip2region includes both families. The running API owns download permission, concurrency, integrity checks and activation. A busy or failed file produces a nonzero result, including partial failures. Disconnect and shutdown cancel pending work. A cancellation check after acquiring an update slot prevents queued requests starting during shutdown. Completed publications remain active. Four pipe connections can be served concurrently. A saturated or inaccessible pipe can time out. The CLI never falls back to writing files.
- **Automated verification** — `dotnet build src/IPInfo.csproj` passed with zero warnings and errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 361/361 in Debug and Release. Linux AMD64 ran 88/88 Release tests in CommandTests, IpDatabaseUpdaterTests, ReaderTests and QqwryDbProviderTests. Coverage includes independent CLI processes on both systems, malformed requests, disconnection, server shutdown, scheduling conflicts, fixed paths, force, disabled downloads, partial failure and unavailable IPC. Docker build from src and `docker compose config -q` passed.
- **Manual verification** — Used `docker exec` with a non-root API and loopback fixtures in an isolated container. Targeted, forced and all-provider checks activated files immediately. Readiness and lookup returned 200. A competing QQWry update returned Busy and exit 1. Invalid arguments returned 2. UID 65534 lacked socket write access and received exit 3. UID 1654 retained status access. In a separate read-only container with writable /tmp and downloads disabled, status returned 0 and force returned 1 even with an enabling environment override on the client. No live publisher or production service was used.
- **Rollback** — Stop the service and rebuild accepted B8 commit `f3c87bb`. Managed file formats are unchanged. Accepted implementation `95be101`.

### B8 implementation and verification

- **Scope** — Plan revision `d732087`. B7 implementation `2c57a72` accepted. `src/DatabaseManagement/VersionStore.cs` owns immutable files and atomic metadata replacement. `src/Providers/LocalDatabase.cs` connects each managed file to the scheduler, opens a reader before committing the pointer and switches readers under a short lock. Requests already reading the old version finish before its disposal. Each XDB family has independent storage. The QQWry watcher, polling options and related tests have been removed. See README.md and AGENTS.md for operating instructions.
- **Storage** — Use one application writer per data root. Reserved version names contain installation order, source month or tag when available, and SHA-256. The current and previous valid files survive cleanup. A committed pointer takes precedence over a newer interrupted write. Recover missing metadata from checksummed, readable files. Fallback sets repairNeeded so an eligible startup check bypasses freshness shortcuts. Missing check history or validators cannot be reconstructed. Fixed files never receive metadata. B7 staging files and the legacy root qqwry.dat are left untouched. Select existing data with fixed paths or allow new downloads.
- **Age policy** — Default warning after 90 days, no hard expiry unless MaxAgeDays is set. Use embedded build dates or dated QQWry releases. Unknown dates remain usable. Track installation, check and update times separately.
- **Automated verification** — `dotnet build src/IPInfo.csproj` passed without warnings or errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 347/347 in both Debug and Release. Linux AMD64 ran the Release assembly under the non-root .NET 10 runtime with external networking disabled. All 74 tests in IpDatabaseUpdaterTests, ReaderTests and QqwryDbProviderTests passed. Tests include different MMDB revisions, overlapping XDB lookups, failed pointer replacement, simulated disk states before and after commit, damaged content, missing and malformed metadata, conditional checks, hard expiry and restart-only fixed files.
- **Manual verification** — Docker build from src and `docker compose config -q` passed. A loopback fixture server inside an isolated Linux container supplied all five files to UID 1654. Verified five metadata files, successful readiness, public and QQWry-specific queries and sanitized logs. Killed the container after publication and reused the volume with downloads disabled. Readiness, / and /ip/8.8.8.8 returned 200. No external publisher or production deployment was involved. This checks process restart, not filesystem durability under power loss.
- **Rollback** — Stop the application and preserve the data directory. Rebuild accepted B7 commit `2c57a72` with downloads disabled and point fixed paths at retained data files. Avoid running two writers. Accepted implementation `f3c87bb`.

### B7 implementation and verification

- **Scope** — Plan revision `d1ad5d8`. `src/Services/IpDatabaseUpdater.cs` starts an independent loop for each eligible physical file. `src/DatabaseManagement/DatabaseUpdates.cs` gates scheduled and explicit requests, including forced attempts. Fixed paths and disabled providers are excluded. Enabled=false prohibits upstream requests. Automatic=false and per-provider AutoUpdate=false suppress scheduling. A shared limit defaults to two, with location files queued before ASN and a separate lock per file.
- **Acquisition** — `DatabaseDownloader.cs` checks UTC month versions, falls back one month only on a cold current-file 404, and uses ETag or Last-Modified when available. QQWry uses a dated GitHub release asset. See README.md for custom URLs and templates. The named HTTP client suppresses URL logging and honors system proxies. Each attempt has a ten-minute budget. Cold and warm failures use the backoff schedule under validation, activation and recovery with 10% jitter, Retry-After and reduced retries on persistent HTTP errors.
- **Validation** — `DownloadContent.cs` limits metadata to 1 MiB, downloads to 256 MiB and expanded MMDB to 512 MiB. Check transfer length, gzip integrity, advertised DB-IP SHA-1 on decompressed bytes, QQWry release SHA-256 when supplied, local SHA-256, build ordering and reader validation. Custom mirrors do not consult publisher metadata. The default DB-IP checksum parser depends on the publisher page format. Review that integration when the site changes.
- **Automated verification** — `dotnet build src/IPInfo.csproj` passed with zero warnings and errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 343/343 in Debug and Release. Fake HTTP tests cover year rollover, active month skipping, conditional and forced requests, invalid payloads and hashes, retries, cancellation, periodic checks, bounded concurrency, fixed paths and denial without network traffic.
- **Manual verification** — Docker build from src and `docker compose config -q` passed. A non-root Linux container with external networking disabled used a loopback test server and generated fixtures. Four candidate files and one QQWry file were written. Liveness succeeded before the delayed QQWry response, then a public query changed from 503 to 200. The test URL query secret was absent from logs. With downloads disabled the server saw zero requests and the data directory stayed empty. Upstream metadata was inspected separately. No production update, deployment or data redistribution occurred. The release conditions below remain open.
- **Rollback** — Revert accepted implementation `2c57a72` and rebuild the image to restore B6 scheduling. The old updater ignores the incoming directories.

### B6 implementation and verification

- **Scope** — Plan revision `67e4a17`. `src/Endpoints/IpInfoEndpoints.cs` maps GET-only self and explicit lookups, the literal /ip/plain route and /openapi/v3.json. `IpLookupService` renders 16 standard properties with nulls or 20 detailed properties. Removed the legacy array DTO and caller fields. Detailed source records preserve original names and optional QQWry unstructuredLocation. See README.md for calls and examples.
- **Validation** — Reject repeated, empty or invalid lang, provider and details values before handling special addresses. Named providers restrict all reads. Special addresses produce empty diagnostics. Plain text requires only a resolved caller. The endpoint applies Content-Language and Vary according to negotiation. Program.cs enables Problem Details for unhandled failures and empty error responses and includes Retry-After on 429.
- **Verification** — `dotnet build src/IPInfo.csproj` passed with zero warnings and errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 304/304 in Debug and Release. Endpoint tests cover both address families, all three lookup routes, exact fields, original records, language headers, partial availability, healthy misses, explicit ASN-only success without geography, malformed options, cold start, plain text and errors.
- **Manual checks** — Docker build from src succeeded. An offline Linux container loaded five generated read-only fixtures. Verified self, IPv4, IPv6, plain text, original QQWry, ASN-only, English and Chinese, special addresses, invalid language (400), unsupported family (422), metadata and both health endpoints. Independent OpenAPI validators checked the served 3.1 document, both examples and ten actual JSON responses. Validation tools and fixtures are external to the application.
- **Remaining work** — Keep the embedded `src/Endpoints/openapi.json` synchronized with route changes. See B10 for the health, metadata, rate-limit and logging contracts. B13 owns the release version.
- **Rollback** — Revert accepted implementation `7c9ea50` to restore the B5 array response.

### B5 implementation and verification

- **Scope** — Plan revision `bef04b4`. The services registered in `src/Services/ServiceRegistration.cs` are internal. No additional runtime packages, network calls or operator configuration are required.
- **B6 integration** — Call `LanguageNegotiator.Select` with the explicit value or null and the Accept-Language header. A null result means invalid explicit language (400). Validate options before special IP handling. Apply the returned ContentLanguage when present and VaryByAcceptLanguage flag. Pass the winning LookupResolution and LanguageChoice to `LookupLocalizer.Render`. Use the returned fields, FieldLanguages and FieldSources together. Keep the original Sources from resolution. Never localize diagnostics or network names.
- **Identity and display** — `src/Localization/PlaceIndex.cs` loads an embedded read-only index. B4 uses scoped aliases for comparisons without modifying raw records. Rendering fills a missing verified CN region code in every mode. English and Chinese displays use the municipality at both levels. Original mode retains the winning source spellings and missing labels. Optional local name sources can implement IAdditionalPlaceNames.
- **Data** — [Bundled notices and pinned inputs](src/Localization/Data/NOTICE.txt) cover Unicode CLDR 48 (Unicode License v3) and the June 2023 administrative snapshot from Administrative-divisions-of-China (WTFPL v2). The index includes seven continents, 249 countries and territories, 34 CN subdivisions including four municipalities, and 333 prefecture-level entries. Data updates require an application release. No GeoNames dump or IP records are bundled.
- **Measured coverage** — For [ip2region revision cbedc516](https://github.com/lionsoul2014/ip2region/tree/cbedc5162f6f6731ce94ce9b11af3205f5ccbe0d/data), enumerate distinct CN region/city pairs separately in each XDB, excluding empty and zero fields. A Linux offline check matched 337/384 IPv4 and 250/343 IPv6 pairs by parent and alias and verified all three rendering modes for matches. These counts measure dictionary coverage only. County-level entries, historical names and inconsistent hierarchies may remain untranslated. Use provider translations and per-field fallback outside the index.
- **Verification** — `dotnet build src/IPInfo.csproj` passed with zero warnings and errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 273/273 in both Debug and Release. `LocalizationTests.cs` exercises language weights, aliases, invalid options, missing names, municipality display, identical names in different regions, provenance, single-provider selection and conflict isolation. Docker build from src and .NET publish included the notices. The offline image check ran as UID 1654.
- **Rollback** — Revert accepted implementation `c6ed22d` to restore the B4 alias set. No operator data or deployment changed.

### B4 implementation and verification

- **Scope** — Plan revision `dd95cd1`. `src/Resolution/LookupResolver.cs` reads each selected provider once, keeps the original records and statuses, and resolves ISP separately from ASN and organization. `Resolve(address, provider)` restricts all reads to an enabled provider when specified. A successful geographic miss remains distinct from total geographic failure. Explicit ASN-only reads can succeed with geographic found false.
- **Selection** — `Geography.cs` applies country, country-specific and global priorities. Fallback keeps one geographic record. Merge fills missing fields only across compatible identities and tracks camelCase field sources. Coordinates retain their precision and source as a pair. A change to a more specific identity invalidates coarser coordinates.
- **Identity** — `PlaceIdentity.cs` compares verified region codes, exact names, provider translations and the B5 parent-scoped index. Preserve unrecognized QQWry text in source records without guessing structured fields.
- **HTTP** — `ServiceRegistration.cs`, `IpLookupService.cs` and `IpInfoEndpoints.cs` share the resolver. B6 exposes provider selection, merged fields and diagnostics.
- **Verification** — `dotnet build src/IPInfo.csproj` succeeded with zero warnings and errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 234/234 in both Debug and Release. `ResolutionTests.cs` includes generated MMDB/XDB files and controlled provider failures. Matching Zhejiang/Hangzhou aliases retained coordinates, conflicting Jiangsu/Nanjing and Shandong/Jinan records kept Nanjing without Jinan coordinates, and an explicit ASN lookup made zero geographic reads.
- **Manual checks** — Docker build from src succeeded. An offline Linux container loaded five generated read-only files. Self, IPv4, IPv6, loopback, metadata and both health endpoints succeeded. Legacy arrays retained separate source values, including empty QQWry entries for IPv6.
- **Rollback** — Revert accepted implementation `73ba26f` to restore B3 lookup behavior. No data migration, deployment or external publication occurred.

### B3 implementation and verification

- **Scope** — Plan revision `ba5ea12`. `src/Networking` accepts bare IPv4 and IPv6 literals, rejects legacy abbreviated or octal IPv4, ports, brackets and zone IDs, and normalizes mapped addresses before classification. Use the [IANA IPv4](https://www.iana.org/assignments/iana-ipv4-special-registry/iana-ipv4-special-registry.xhtml) and [IPv6](https://www.iana.org/assignments/iana-ipv6-special-registry/iana-ipv6-special-registry.xhtml) special-purpose registries when reviewing the local tables. Globally reachable exceptions take priority over parent ranges. Teredo, 6to4 and unallocated IPv6 space are treated as reserved.
- **Caller** — `Program.cs` and `ClientIpResolver` resolve the caller once before rate limiting. The application owns X-Forwarded-For parsing and disables automatic framework forwarding. In Trusted mode an empty or invalid hop stops traversal. Configure actual peers before deploying behind a proxy. See README.md for settings.
- **HTTP** — `IpInfoEndpoints` and `IpLookupService` support both families for self and explicit queries. Removed the global database gate. Special addresses bypass readers and return null data fields. Family support and availability determine 422 and 503 for public targets.
- **Verification** — `dotnet build src/IPInfo.csproj` succeeded with zero warnings and errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 208/208. Tests cover address boundaries and exceptions, strict parsing, mapped networks, multi-line proxy chains, trust limits, rate keys, offline special addresses and IPv6-only data.
- **Manual checks** — Docker build from src passed. Offline Linux containers with generated QQWry and IPv6 XDB fixtures and automatic framework forwarding enabled at the host returned 127.0.0.1 by default and in Disabled mode, 1.1.1.8 with the configured trusted chain and 8.8.8.8 in TrustAll. Mapped IPv4, IPv6, loopback, metadata and liveness returned 200. Abbreviated IPv4 returned 400.
- **Rollback** — Revert accepted implementation `17d3f64` to restore B2. This also restores unrestricted forwarding and IPv4-only HTTP location queries. No operator files or deployments changed.

### B2 implementation and verification

- **Scope** — Plan revision `29af626`. In `src/Providers`, DB-IP City Lite and ASN Lite use separate memory-mapped readers. Both require dual-stack MMDB v2. The tested ASN product identifies itself as `DBIP-ASN-Lite (compat=GeoLite2-ASN)`. The pinned decoder cannot query the bare `DBIP-ASN-Lite` type. Reject incompatible files independently. ip2region uses IP2Region.Net 3.0.2 in Content mode with separate IPv4 and IPv6 XDB v3 readers. QQWry remains optional and IPv4-only.
- **Ownership** — `src/Services` shares readers across capabilities and disposes them at shutdown. DAT and XDB return location and ISP together. ASN cannot satisfy a location request. Each new reader loads a fixed file or its directory's metadata.json currentFile. Restart after replacing these files.
- **Automated checks** — `dotnet build src/IPInfo.csproj` passed with zero warnings and errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 91/91. Generated fixtures in `tests/IPInfo.Tests` cover hits, misses, incorrect products and families, corruption, placeholders, coordinates, concurrent access, disposal and partial availability.
- **Real files** — Windows and offline Linux AMD64 each completed 100,000 combined lookups over eight addresses with zero differences from serial results. Files could be reopened exclusively after disposal. For 2400:3200::1 the readers returned Hangzhou, 杭州市 and ASN 37963. Sources can disagree. For 114.114.114.114 they returned Jinan and 南京市. Source selection belongs to B4.
- **HTTP checks** — `docker build -f src/Dockerfile src` succeeded. An offline container with four read-only files served /, /ip/8.8.8.8, /ip/223.5.5.5, /db-info and both health checks. Metadata listed four filenames without directories.
- **Rollback** — Revert accepted implementation `fb82171` to restore the B1 QQWry-only runtime. No database migration, deployment or data distribution occurred.

### B1 implementation and verification

**Scope** — Plan revision `b693a0a`. Accepted implementation `4649df4`. The only geographic sources in the catalog are DB-IP City Lite, ip2region and optional QQWry. DB-IP ASN Lite supplies network information. The two DB-IP editions share the MMDB reader dependency. No separate vendor city provider, credential flow or archive updater is registered.

- `src/Configuration` binds and validates the eight configuration sections, including provider paths, priorities, proxy and rate settings, readiness and update permissions. Noncritical language and scheduling errors fall back with a warning. Indexed provider settings are rejected.
- `src/Providers` describes capabilities, physical files and supported address families. `src/Services/ServiceRegistration.cs` registers shared instances. The existing QQWry reader exposes both capabilities in a single read. `src/Models/IpLookupResponse.cs` defines 16 standard and four additional detailed properties.
- **Verification** — `dotnet build src/IPInfo.csproj` succeeded with zero warnings or errors. `dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj` passed 69/69. Tests include defaults, overrides, rejection of obsolete provider settings, path collisions, capability sharing, HTTP regression coverage and standard/detailed JSON serialization. Docker build from `src` and Compose validation passed. Offline Linux AMD64 runs as UID 1654 returned live 200 and ready 503 with no files. Read-only QQWry fixture runs returned 200 for both health endpoints, self lookup, explicit lookup and metadata. Invalid provider configuration failed startup. The temporary QQWry shell updater installed and then skipped identical mock content. Verified that both Docker and .NET publish exclude local development settings.
- **Rollback** — Revert the B1 implementation commit to restore the prior application snapshot. That snapshot predates the provider removal and development-settings exclusion. Do not deploy it without reviewing those differences. No operator data migration occurred.

### B0 technical results — 2026-12-20

**Disposition** — Accepted. See commit `b3db65b` for the experimental evidence. The isolated harness changed no production files.


#### Reproduction environment

An isolated net10.0 Release console harness used SDK 11.0.101, .NET runtime 10.0.16, `MaxMind.GeoIP2` 6.2.0 with `MaxMind.Db` 5.3.0, and [IP2Region.Net 3.0.2](https://www.nuget.org/packages/IP2Region.Net/3.0.2). Windows x64 and Docker Desktop Linux AMD64 used the same assemblies. Linux ran in `mcr.microsoft.com/dotnet/aspnet:10.0` as UID 1654 with networking disabled, a two-CPU quota and 2 GiB memory limit for the benchmarks. Copy input files to container-local storage before timing. The harness and datasets are disposable, outside Git. Recreate them from this procedure using fresh snapshots. Do not rely on a previous machine's temporary directory.

#### Acquisition and reader compatibility

| File | Installed bytes | Version and verification |
|---|---:|---|
| DB-IP City Lite | 125,263,009 | 2026-12-01, decompressed SHA-1 `a7403d07372b8165fa2012ad9fb8ef6aea0b4a1e` |
| DB-IP ASN Lite | 9,732,632 | 2026-12-01, decompressed SHA-1 `3676b2c5b9f79112809a7338ad95c38186782224` |
| ip2region IPv4 | 11,123,930 | XDB v3, 2026-12-17, Git blob `f7b3b531f4b59f0e70b28020971d38e00cc67028` |
| ip2region IPv6 | 37,283,723 | XDB v3, 2026-12-17, Git blob `a65bdc5ab95f9eb03b58e61462a52a47bea2eaaa` |

- Anonymous HTTPS GET of `https://download.db-ip.com/free/dbip-{city|asn}-lite-2026-12.mmdb.gz` returned gzip files of 59,488,534 and 5,282,796 bytes. Both decompressed files matched the publishers' SHA-1 values. Compare on the correct representation and retain SHA-256 locally. Both had ETag and Last-Modified headers.
- `DatabaseReader` with `FileAccessMode.MemoryMapped` read both families using `TryCity` and `TryAsn`. Actual metadata types were `DBIP-City-Lite` and `DBIP-ASN-Lite (compat=GeoLite2-ASN)`. Validate the ASN compatibility suffix when checking types. 8.8.8.8 yielded Mountain View / 15169 / Google LLC. 2400:3200::1 yielded Hangzhou / 37963.
- Fetch `data/ip2region_v4.xdb` and `data/ip2region_v6.xdb` from the upstream repository. Both local Git blob identifiers matched the [data directory](https://github.com/lionsoul2014/ip2region/tree/master/data). Both raw endpoints returned 304 with zero payload on `If-None-Match`. Check family and format in the header. The reader returned five pipe-separated fields in country, region, city, ISP, country-code order.

#### Coverage and conflicts

Compare each provider against external references without contacting the sampled hosts. Store aggregates only. The sample contained 455 observations (453 distinct addresses), 281 IPv4 and 174 IPv6. It is a convenience sample with overlapping networks and two repeated addresses. It cannot establish worldwide accuracy.

1. Take the first 100 connected probes per country from the [RIPE Atlas public probe API](https://atlas.ripe.net/api/v2/probes/) with `country_code` US, DE and CN, `status=1` and `page_size=100`. Retain public probes with geometry and global addresses, counting each available family. This yielded 375 observations (150 US, 106 DE, 119 CN). Tags included 109 home, 21 office, 22 datacentre and only one explicit ISP observation. Carrier and mobile coverage needs broader sampling before accuracy claims.
2. From the [AWS published ranges](https://docs.aws.amazon.com/vpc/latest/userguide/aws-ip-ranges.html) dated 2026-12-20, use the second address of the first ten EC2 prefixes per family for us-west-2, ap-northeast-1, eu-central-1 and ap-southeast-2 with matching network border group. Use longest-prefix matching against the [AWS geolocation feed](https://ip-ranges.amazonaws.com/geo-ip-feed.csv), since a region alone can misidentify a local zone.

| Metric | Atlas (375) | AWS (80) | Total (455) |
|---|---:|---:|---:|
| DB-IP city present | 375 | 80 | 455 |
| ip2region city present after placeholder cleaning | 336 | 79 | 415 |
| ip2region ISP present | 268 | 78 | 346 |
| DB-IP ASN present | 371 | 72 | 443 |
| DB-IP country matches reference | 357 | 78 | 435 |
| ip2region country matches reference | 361 | 76 | 437 |
| Country disagreement between providers | 18 | 6 | 24 |

DB-IP coordinates were present in all observations. Median distance to Atlas probe coordinates was 11.0 km, with 238/375 within 50 km. Atlas coordinates are approximate. DB-IP ASN matched Atlas in 360/375 observations. AWS literal city labels matched in 37/80 DB-IP and 58/80 ip2region results. Frankfurt vs Frankfurt am Main and Tokyo vs Shibuya City illustrate alias and administrative-level differences. These counts measure literal equality only.

Separate DNS examples are conflict fixtures, excluded from the reference sample. 114.114.114.114 yielded Jinan versus 南京市, 168.95.1.1 yielded TW versus CN, and 2001:4860:4860::8888 yielded Montreal versus Miami. Do not use anycast addresses as fixed location truth.

#### Localization evidence

- DB-IP returned Chinese country names in 455/455 observations, Chinese subdivision and city names in 0/455, and native subdivision ISO codes in 0/455. Keep the offline dictionary and nullable `regionCode`.
- [Unicode CLDR territory names](https://github.com/unicode-org/cldr-json/tree/main/cldr-json/cldr-localenames-full/main) in English and Simplified Chinese covered 250/252 GeoNames countryInfo identifiers, excluding historical AN and CS. All seven continent labels were present. [CLDR subdivision files](https://github.com/unicode-org/cldr/tree/main/common/subdivisions) contained 34 CN entries in each language. Country-scoped exact English matching returned a unique candidate for 415/455 DB-IP observations. Verify current ISO status and administrative level separately. Unmatched or ambiguous examples such as State of Berlin and Zurich require reviewed aliases or null.
- [GeoNames CN.zip](https://download.geonames.org/export/dump/) contained 31 ADM1 and 360 ADM2 rows with Chinese aliases. 349 ADM2 rows matched a simple administrative-suffix check. A province-scoped Chinese alias lookup with municipality handling matched 33/35 distinct CN-coded XDB region/city pairs. The two unmatched pairs involved 香港岛 and 九龙 under 香港特别行政区. Do not force them into mainland mappings. See the B5 verification record for the packaged index and full XDB pair counts.

#### Concurrency and resource measurements

Use one searcher per address family. Precompute sequential answers for all 455 observations. Compare 100,000 cyclic parallel queries with up to eight workers against those answers per platform and mode.

- **Use Content for XDB in B2.** Shared `CachePolicy.Content` returned zero mismatches on Windows and Linux. Shared unsynchronized `CachePolicy.VectorIndex` threw `ArgumentOutOfRangeException` on both platforms. The Windows stack included `FileCacheStrategy.GetData` and buffered stream reads. A single lock across vector lookups eliminated failures in the rerun. Never rely on an untested shared file cursor. Add a regression test for the pinned client.
- Warm 3,000 iterations then time 30,000 serial cyclic lookups per case with Stopwatch. Combined means a single family-specific XDB search plus both MMDB lookups. Figures below are from a container-local Linux run, in microseconds. They exclude HTTP, fusion, localization, JSON and deployment overhead.

| Mode | XDB P50 / P95 / P99 | Combined P50 / P95 / P99 | Process peak RSS |
|---|---|---|---:|
| Content | 0.4 / 1.1 / 1.5 | 15.4 / 22.0 / 44.8 | 176 MiB |
| VectorIndex, serialized concurrency test | 6.0 / 17.6 / 30.2 | 20.6 / 37.3 / 60.3 | 133 MiB |

The vector-index combined P95 rose to about 2.18 ms when reading a Windows-host bind mount through Docker Desktop. Storage placement materially affects comparisons. These measurements do not certify the B12 HTTP targets.

- **Activation experiment** — Four concurrent readers queried 8.8.8.8 and 2400:3200::1 while four distinct copies of the same City file were preloaded and published. Replace a temporary pointer by same-directory rename, switch the active reader under a short lock, wait for its predecessor's references to drain and then dispose. Old reads overlapped all four switches on each OS. The warmed run with both XDB generations resident completed 17,094 paired reads on Windows and 21,384 on Linux with zero failures. Windows process peak was 154 MiB and Linux 308 MiB. Linux cgroup peak was 702,357,504 bytes including temporary copies and filesystem cache. Measure actual steady-state and update peaks separately in B12.
- **Recovery experiment** — An incomplete temporary pointer left the active file usable. Truncating the active copy after disposal triggered a reader failure and the previous copy opened successfully. This tested primitives with identical snapshots. See B8 for application recovery and concurrent XDB retirement tests.
- **IPC experiment** — Parent and child .NET processes exchanged a request and response through `NamedPipeServerStream` with `CurrentUserOnly` and `NamedPipeClientStream` on Windows and Linux as the non-root container user. Prefer this shared API. See B9 for identity, permission and concurrency checks.

#### Source conditions and items for owner review

| Source | Evidence and action before use |
|---|---|
| [DB-IP City](https://db-ip.com/db/download/ip-to-city-lite) and [ASN](https://db-ip.com/db/download/ip-to-asn-lite) | Both Lite pages specify CC BY 4.0, attribution and a link on web pages using results. Include notices and downstream guidance. Public download tests establish access only. Confirm permitted unattended retrieval and usage terms before shipping scheduled downloads. |
| [ip2region](https://github.com/lionsoul2014/ip2region) | The project [software license](https://github.com/lionsoul2014/ip2region/blob/master/LICENSE.md) offers Apache-2.0 or MIT. The tested NuGet package declares Apache-2.0. Data updates are irregular. Separate rights for the full upstream data and automated use were not established. Do not bundle the data. Resolve terms before release. |
| [QQWry mirror](https://github.com/metowolf/qqwry.dat) | The mirror documents retrieval and version discovery. No independent grant for the underlying data was established. Keep optional, require operator rights and review any automatic source before enabling it. |
| [Unicode CLDR](https://github.com/unicode-org/cldr-json/blob/main/LICENSE) and [GeoNames](https://www.geonames.org/export/) | Preserve Unicode License v3 notices. Credit GeoNames with a reference or link, document modifications and retain attribution. Pin inputs and validate derived dictionary provenance before packaging. |

**Release conditions** — Resolve outstanding data terms before shipping affected automatic downloads or distributing data. The remaining operational tests belong to their implementation batches.
