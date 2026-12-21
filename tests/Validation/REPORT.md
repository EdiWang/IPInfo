# IPInfo B12 validation report

## Reproduce the run

Use PowerShell 7, a .NET SDK with file-based app support (tested with 11.0.101 targeting net10.0), and a Linux AMD64 Docker host with cgroup v2, memory.peak and procfs. Use a dedicated input directory outside the repository containing the four authorized, unmodified files listed below. The lab needs access to build dependencies and container images. Database requests stay on loopback. No snapshot is bundled.

```powershell
dotnet build src/IPInfo.csproj
dotnet test tests/IPInfo.Tests/IPInfo.Tests.csproj -c Release
./tests/Validation/Run.ps1 -Files 'E:\IPInfoSnapshots' -CaseSeconds 6 -Workers 8 -SoakSeconds 300
```

The script prints its temporary results directory. Keep the logs locally. It builds a uniquely tagged image and uses a new volume, then removes the lab containers, volume and image. The input directory is mounted read-only. The optional lab is independent of xUnit. A failed real-data assertion can reflect changed publisher coverage. Review the snapshot and probes before concluding that a regression occurred.

- `startup.txt` contains seconds from invoking Docker to first successful readiness and all four files available. Polling includes CLI process time.
- `cold.json`, `steady.json` and `activation.json` record the installed versions. `check.txt` records known-address checks. `matrix.txt`, `soak.txt` and `load.txt` contain client counts, rates and latencies. The first row of each run is warmup.
- In each API log, lines with the second field `sample` give UTC time followed by cgroup current and peak, process RSS, file-backed RSS, estimated managed live bytes and cumulative managed allocation bytes. All sizes are bytes. `maps.txt` isolates MMDB mappings in KiB. `updates.jsonl`, `update-errors.txt` and `watch.txt` cover the switch and rejection checks.

## Baseline and inputs

Measured on 2026-12-21 against the application at `197f1bf` with plan revision `01cdaa6`. No service changes were made for the benchmark. Intel Core i7-13700KF, Docker Desktop Linux AMD64 under WSL2, kernel 6.18.58.1, 24 logical CPUs visible to Docker. API quota 200000/100000 µs (2 CPUs), 2 GiB memory, no extra swap, UID 1654, .NET and ASP.NET Core 10.0.16 Release. Inputs were served from memory by a separate container. The managed files resided on a Docker volume. The application, load generator and mirror shared an isolated network namespace, with separate resource accounting. Rate limiting and query logging were disabled. The built-in readiness check remained active.

| Local input | Snapshot | Installed bytes | SHA-256 of installed data |
|---|---|---:|---|
| city.mmdb.gz | DB-IP City Lite 2026-12-01 | 125263009 | `dc396b232a99182db699de768ac8348556b8c6a4c7c5b2bd50620c521560a9dd` |
| asn.mmdb.gz | DB-IP ASN Lite 2026-12-01 | 9732632 | `c9d3c3f57a9dc394e754094f5ff8d596857066efd4a5a862afe817bc97b98f66` |
| 4.xdb | ip2region IPv4 2026-12-17 | 11123930 | `b2a4513fb7f0a2fb4c7e17f47cb6628f5c7bf9a701678ebd49d09636ec861996` |
| 6.xdb | ip2region IPv6 2026-12-17 | 37283723 | `ff19d609aed160428dc1070af2a9bcd1ddefbb2e74704086f6da701e4ef586f4` |

Downloaded from the [DB-IP City](https://db-ip.com/db/download/ip-to-city-lite), [DB-IP ASN](https://db-ip.com/db/download/ip-to-asn-lite) and [ip2region](https://github.com/lionsoul2014/ip2region/tree/master/data) sources described in [PLAN.md](../../PLAN.md). Decompressed SHA-1 values and XDB Git blob IDs matched B0. Credit [DB-IP](https://db-ip.com/) under [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). These samples use merged, localized results.

The real-data suite checked 8.8.8.8, 223.5.5.5, 2400:3200::1 and 2606:4700:4700::1111 in English, Simplified Chinese and original mode. All twelve pairs had 16 standard and 20 detailed properties, identical shared values, a city and ASN, and three completed source reads. Examples include Mountain View with AS15169 and Hangzhou / 杭州市 with AS37963. These are compatibility checks, not an independent geographic accuracy study.

## HTTP results

Eight concurrent closed-loop clients used pooled HTTP connections and read the entire response. Each timed request ran from client dispatch through body receipt. Count non-200 responses, empty bodies and transport failures as errors. Percentiles use nearest ranks in 10 µs buckets capped at one second. The driver precomputed targets with seed 12345, drawing from eight IPv4 /8s and four IPv6 /32s. A random family case cycles through 8192 entries. Repeated cases use 8.8.8.8 or 2400:3200::1. Each case had six seconds after a common ten-second mixed warmup. No public network, TLS or reverse proxy time is included.

| Family | Targets | JSON | Language | Requests/s | P50 ms | P95 ms | P99 ms |
|---|---|---|---|---:|---:|---:|---:|
| v4 | random | standard | en | 43993 | 0.13 | 0.44 | 1.42 |
| v4 | repeat | standard | en | 49213 | 0.12 | 0.40 | 1.37 |
| v6 | random | standard | en | 50582 | 0.12 | 0.37 | 1.35 |
| v6 | repeat | standard | en | 52339 | 0.12 | 0.37 | 1.30 |
| v4 | random | standard | zh | 50329 | 0.12 | 0.34 | 1.30 |
| v4 | repeat | standard | zh | 52450 | 0.12 | 0.34 | 1.17 |
| v6 | random | standard | zh | 49847 | 0.12 | 0.39 | 1.42 |
| v6 | repeat | standard | zh | 45786 | 0.13 | 0.42 | 1.40 |
| v4 | random | detail | en | 47534 | 0.12 | 0.41 | 1.41 |
| v4 | repeat | detail | en | 48535 | 0.12 | 0.41 | 1.38 |
| v6 | random | detail | en | 52076 | 0.12 | 0.37 | 1.11 |
| v6 | repeat | detail | en | 49555 | 0.12 | 0.40 | 1.34 |
| v4 | random | detail | zh | 42506 | 0.13 | 0.49 | 1.54 |
| v4 | repeat | detail | zh | 41285 | 0.15 | 0.47 | 1.53 |
| v6 | random | detail | zh | 46713 | 0.13 | 0.43 | 1.33 |
| v6 | repeat | detail | zh | 48493 | 0.13 | 0.41 | 1.17 |

Across 4,627,567 measured requests, zero HTTP errors. Standard JSON averaged 49,318 requests/s and detailed JSON 47,088 requests/s (total successful responses divided by elapsed time). The slowest per-case P95 and P99 were 0.49 and 1.54 ms. A one-second check of the response watcher overlapped the repeated IPv4 Chinese detailed case. Treat small differences between cases as noise. These single-run results are a baseline, not production capacity or release gates.

## Startup and memory

On an empty managed volume, the first successful readiness probe took 0.82 s and all four files were available after 1.23 s. These measurements include local HTTP transfer, decompression, validation, publication and Docker launch. Upstream internet transfer time is excluded. Empty-volume cgroup high-water mark was 394.8 MiB. Recreating the API on the same volume with automatic checks disabled gave readiness at 0.72 s and confirmation of all files at 0.94 s. The OS page cache was warm.

The mixed run cycled through equal shares of IPv4/IPv6, English/Chinese and standard/detailed responses with randomized addresses. After a fresh ten-second warmup, ten consecutive 30-second windows produced **15,060,851 requests, zero HTTP errors and 50,203 successful requests/s**. The lowest window averaged 47,670 requests/s. The highest window P95 was 0.37 ms and the highest P99 was 1.40 ms. These are window maxima, not percentiles averaged across windows.

| Metric, MiB | Median | Highest sample |
|---|---:|---:|
| Container memory.current | 106.39 | 111.82 |
| API process RSS | 185.86 | 187.89 |
| File-backed RSS | 87.59 | 87.59 |
| Managed heap estimate | 52.02 | 56.16 |

One-second samples came from a validation-only .NET startup hook. The cgroup lifetime high-water mark was 116.02 MiB. Cgroup charging of shared pages can differ from process RSS. The figures overlap and must not be added together. At the end, /proc/1/smaps showed 17,560 KiB resident for City and 4,068 KiB for ASN. The slope of GC.GetTotalAllocatedBytes divided by request rate gave about 14,680 allocated bytes per request, including background work and sampling. This is allocation traffic, not retained memory.

Median container usage changed from 106.33 to 107.04 MiB between the first and last 30 samples. Corresponding managed estimates changed from 52.08 to 52.89 MiB. No sustained runaway growth appeared in five minutes. A longer production soak and additional release cycles would be needed to rule out slower leaks.

## Concurrent updates and faults

A separate end-to-end run of the wrapper with shortened matrix and soak retained the full activation phase. After ten seconds of warmup, eight clients completed 1,176,199 mixed requests in 30 s, with zero HTTP errors (39,207/s, P95 0.38 ms, P99 1.42 ms). A concurrent watcher alternated two known addresses and verified **140,260 detailed bodies byte for byte**, including records from ip2region. This adds load beyond the eight clients.

Both XDBs alternated between their original bytes and copies with one changed reserved header byte. Three cycles produced 12 file activations. Six truncated candidates (128 bytes each) were rejected with failed CLI results. Both prior checksums and availability survived every rejection. All attempts fit inside both readers' measurement windows. The container peaked at 380.94 MiB, with 314.81 MiB maximum sampled RSS and 97.30 MiB maximum sampled managed heap. File cache and retained rollback files contribute to the post-update footprint. The padding-only change exercises replacement and disposal. Separate deterministic tests use different record contents to verify that newly started queries see new data.

A further disposable-volume test stopped the API after a switch, truncated the current IPv4 XDB to 64 bytes and restarted with automatic checks disabled. The reader rejected the damaged file, loaded its predecessor and flagged repair only for IPv4. IPv6 kept its active version. The real-data checks still passed. A subsequent CLI check cleared the repair flag. This destructive test was restricted to a temporary copy and is separate from the default wrapper.

## Storage comparison and acceptance

The Linux volume baseline met the proposed 10 s readiness, 512 MiB steady-state memory, 1,000 standard requests/s, 10 ms P95 and 30 ms P99 reference values. Neither the throughput nor the memory figures are guaranteed outside this workload.

**Exception for Windows bind mounts.** A separate read-only comparison disabled downloads, used the same four uncompressed files, fixed paths, 2 CPUs, 2 GiB and no startup hook. Docker Desktop took 22.60 s to become ready with Windows-hosted files during another run. An idle repeat took 12.36 s, compared with 0.63 s for the same fixed files on a Docker volume. All four files were usable in each case. The two Windows measurements exceeded the proposed 10 s reference. Prefer Linux-local storage for comparable results. This comparison does not establish native Linux bind-mount performance or isolate an individual reader as the cause.

The benchmark used a local generator on shared hardware and a finite set of addresses. Transport checks do not evaluate geographic accuracy on every request. No public latency, live publisher availability, optional QQWry performance or long-term RSS guarantee is inferred. Normal CI stays offline. The deterministic suite passed 386/386 in Windows Debug, Windows Release and the Linux AMD64 Release runtime, including interrupted publication, update timeouts, authorization and restart recovery.
