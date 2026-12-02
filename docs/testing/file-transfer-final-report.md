# FSCStorage file-transfer acceptance report — 2026-12-02

## Executive summary

The implementation uses .NET 11, streaming HTTP bodies, stable process-owned upload/download admission and independent shared byte budgets. Atomic settings, exact UI units, retry-safe clients, single-pass verified staging, transactional metadata/refcounts/tenant usage, durable multipart recovery and administrator monitoring are implemented. Dapper/SQLite BLOB GUID handlers, UTC data, tenant permissions and filesystem-backed storage are preserved. WiX SDK/extensions remain at the requested 7.0.1.

P1–P3 are accepted within the documented single-process storage model, supported by deterministic tests, actual SQLite/filesystem integration, real Windows HTTPS, restart/recovery and matched staging measurements. Production release is **NO-GO**: the required full build still fails with WIX7015, and Linux execution plus installed-service/MSI lifecycle have not been verified. Cross-publishing is recorded separately from runtime validation. No WiX license acceptance, service installation, push or deployment was performed.

The application suite passed **501 tests, failed 0, skipped 2 Linux-only checks (503 total)**. Historical phase evidence remains available and must not be confused with final-binary evidence.

## Defect resolution matrix

| Finding | Priority | Resolution | Evidence | Decision |
|---|---|---|---|---|
| Buffered upload before limiter | P1 | Disable form binding; authorize/admit before budgeted body reads; bounded streaming MIME parser | `HttpTransferBoundaryTests`, `StreamingFileUploadServiceTests`, header-only raw TLS 429 | GO |
| Live update resets limiter | P1 | Stable direction counters, two monotonic schedulers, atomic leases; no replacement limiter | `FileTransferLimiterTests`, 1000 active live updates | GO |
| Fractional/large-rate precision loss | P2 | BigInteger/decimal unit conversion and integer canonical bytes; 1…Int64.MaxValue B/s | settings editor/conversion tests, HTTP exact round-trips | GO |
| Partial settings persistence | P2 | All twelve fields plus revision in one SQLite CAS transaction; ordered publication/reconciliation | actual SQLite rollback/concurrent-CAS/restart tests; HTTPS conflict/bypass checks | GO |
| Rejection exposed as HTTP 500 | P2 | Typed direction-specific 429/capacity errors; 413 size errors; unknown completion time does not invent Retry-After | boundary/error tests, HTTPS upload/download denial | GO |
| Redundant hashing/copy reads | P3 | One private verified stage computes SHA256/CRC32/sample while writing; reuse trusted internal artifact | stage/parser compatibility tests; matched 256 MiB benchmark | GO |
| Multipart merge overhead/failure ambiguity | P3 | Verify each part while assembling once; commit file/link/refcounts/session together; durable recovery and explicit retry | service fault tests, actual SQLite completion tests, real HTTPS multipart/restart | GO |
| Missing operational visibility | P4 | Fixed-cardinality meters, bounded real history, admin charts/counters/revisions and health endpoints | monitoring/HTTP/storage tests, authenticated real HTTP and browser evidence | Component verified; P4 release gate remains NO-GO |
| Parallel installer publish race | P4 | Explicit non-assembly project dependencies and ordered publish target | ordinary required build reaches only WIX7015, with zero warnings | Race resolved |
| WIX7015 packaging | P4 | Retain required WiX 7.0.1; identify the actual OSMF EULA prerequisite, without suppressing it | [required build output](evidence/final-build-20261202.txt) | NO-GO |

Independent final review identified the following defects; they were corrected in one focused pass before acceptance:

| Review finding | Correction | Focused proof |
|---|---|---|
| Throwing metric listeners escape timer/I/O paths | Bounded deferred throttle/storage observations, exception isolation and diagnostic failure/drop counters | `TelemetryFailureIsolationTests`; [observed three-test red run](evidence/telemetry-fault-red-20261202.txt), final full-suite green |
| Retryable failed sessions purged before expiry | Retention query excludes retryable completion failures; expiry owns later reclamation | `TerminalPurge_RetainsRetryableFailureAndPartsUntilExpirationCleanup` |
| Cross-volume move exposes partially copied final object | Native rename without implicit copy; private destination sibling, size check, close and atomic rename | paused-copy/cancel/failure `StorageFilePublisherTests`; [actual H:→E: publication](evidence/storage-cross-volume-20261202.json) |
| Filesystem permission failure treated as terminal integrity failure | Retry filesystem UnauthorizedAccess; separate typed business denial | multipart transient IO/permission retry and tenant-denial regressions |
| Disabled zero cleanup interval spins | Positive cancellable disabled wake; enabled minimum advertised and enforced by server/UI | cleanup worker fake-clock and settings boundary tests |
| Deferred tenant usage queue loses/coalesces changes | Recompute logical usage in the same storage/delete transaction | `CommitAndDelete_UpdateLogicalTenantUsageWithinTheirTransactions` |
| Dedup with another extension advertises nonexistent path | Resolve completion/status path from authoritative StoredFileId | actual SQLite/production pipeline `MultipartDedup_CompletedPathsComeFromAuthoritativeStoredObject` |
| Free-space probe queries root instead of mounted directory | Probe full configured directory (Windows native API / Unix statfs-backed DriveInfo) | native Windows probe and injectable monitoring tests; Linux runtime test explicitly skipped |

Visual browser verification additionally reproduced a UTC axis defect: Radzen-created Unspecified ticks were incorrectly converted from local time. The formatter now preserves the series' UTC domain; both UTC and Unspecified regression cases are included, with [observed red evidence](evidence/chart-utc-red-20261202.txt). Explicit Razor suffix rendering was corrected as well. Network verification was repeated against the final UI-inclusive bundle rather than silently reusing the earlier binary's evidence.

## Architecture changes

- Added stable `DynamicBandwidthBudget`, prepaid `BandwidthReservation`, idempotent `TransferLease`, bounded request/response streams, a streaming multipart parser and explicit download result ownership. Removed HTTP `IFormFile`/form buffering from content routes and state replacement on live configuration changes.
- Added typed configuration DTO/controller/policy/coordinator/publisher/reconciliation. Schema V9 adds a singleton configuration revision without rewriting existing setting strings. All twelve values are validated and persisted together; applied/persisted divergence remains visible and recoverable.
- Added immutable internal `StagedFile`, one pooled 256 KiB disk/hash buffer and bounded 4096-byte shared inspection sample. Upload reads remain at most 16 KiB; download reservations/writes at most 64 KiB. Disk buffer size does not enlarge network grants.
- Added transactional storage commit/link/refcount/multipart/tenant-usage operations, shared 64 content stripes, atomic destination publication and tombstone-before-delete. Schema V10 backfills completed multipart tenant links and repairs counts while preserving hashes/content/identifiers. Ambiguous ownership fails migration.
- Added immutable part versions, one-pass verified assembly, durable task restoration and global completing-session reconciliation. Startup recovery reclaims owned abandoned stages/publication siblings/part versions; managed unregistered hash objects require a 24-hour grace and a current catalog recheck under the content gate.
- Added four bounded-label meter families, one global 1-second sampler, bounded 900-interval history, at most 60 returned chart points, cached integrity/recovery/storage diagnostics and admin-only monitoring. No full storage scan occurs per UI poll.
- Public API additions: admin GET/PUT `/ui-api/settings/file-transfer`, admin GET `/ui-api/transfers?windowSeconds=60|300|900`, authorized multipart capabilities and HTTPS health endpoints. Managed generic settings writes are rejected. Existing ranges remain disabled (200/full body); no new 206 support is claimed.
- Both SDKs retain typed 429 handling; bounded GET retry is cancellable. Ordinary POST/completion is not replayed automatically. Retrying a part reopens the same file slice with the same upload/part identity, only after an unambiguous typed 429. Downloads retain response lifetime and stream ownership. Admin numeric Save status compatibility uses a narrow converter.
- No ORM or distributed coordination dependency was added. SQLite SQL remains in repositories. Diagnostic/benchmark/browser tools are outside application dependencies. The client uses the existing Radzen component system. .NET 11 UI analyzer warnings were corrected in the inherited baseline and subsequent builds report zero warnings.

See [transfer control](../architecture/file-transfer-control.md), [storage commit/recovery](../architecture/storage-staging-and-commit.md), [durable task recovery](../architecture/durable-background-task-recovery.md), [admin controls and monitoring](../architecture/transfer-monitoring.md), [client/error contract](../api/file-transfer-clients.md), and [proxy policy](../deployment/bandwidth-and-proxy-configuration.md).

## Bandwidth verification

The final published bundle passed [28 direct HTTPS scenarios](evidence/transfer-operational-20261202.json) and [7 Nginx scenarios](evidence/transfer-proxy-20261202.json), with zero failures. [Direct binary identity](evidence/transfer-operational-binary-20261202.json), [proxy identity](evidence/transfer-proxy-binary-20261202.json) and [browser identity](evidence/ui-20261202/binary.json) all identify server DLL SHA256 `E60E2955A7FA4EE9C875949D3958C6FE32DA97199B21E6214F3B895C0BF9A8E1`. The embedded product revision names the preceding P3 commit because these measurements precede the P4 commit; exact hashes and this commit's diff identify the verified changes. Earlier 6FF and pre-review runs are separately archived.

| Scenario | Configured B/s | Measured aggregate payload B/s | Burst bytes | Result |
|---|---:|---:|---:|---|
| Single 8 MiB upload | 524,288 | 485,922 | 52,428 | PASS |
| Single 8 MiB download | 524,288 | 525,877 | 52,428 | PASS |
| Single 32 MiB upload | 5,242,880 | 5,204,530 | 524,288 | PASS |
| Four uploads | 5,242,880 | 5,224,267 | 524,288 | PASS |
| Four downloads | 10,485,760 | 10,484,385 | 1,048,576 | PASS |
| Parallel resumable parts | 5,242,880 | 5,318,973 | 524,288 | PASS |
| 128 MiB ordinary upload | 52,428,800 | 47,596,058 | 5,242,880 | PASS |
| 256 MiB resumable upload | 52,428,800 | 52,724,070 | 5,242,880 | PASS |
| 1 GiB resumable upload | 52,428,800 | 52,071,422 | 5,242,880 | PASS |
| 1 GiB streamed download/hash | 104,857,600 | 78,401,685 | 10,485,760 | PASS; below ceiling |
| Live reduction | 524,288 | 522,759 **grant** B/s over 2.213084 s | 52,428 | PASS |
| Live increase | 5,242,880 | 5,215,852 **grant** B/s over 1.225613 s | 524,288 | PASS |

Accounting domains are kept separate: client file payload, application HTTP body (including upload MIME), prepaid grants, outstanding grants and physical wire bytes. The live-change rows explicitly report grant deltas. Physical TLS/TCP wire bytes are unavailable; client throughput is not a NIC traffic-shaping proof. Short whole-operation payload rates may exceed the nominal rate within the declared burst; every static measured grant envelope passed.

For the 1 GiB upload, the server consumed 1,073,744,912 HTTP body bytes and prepaid 1,084,903,547 bytes within its 1,087,309,207-byte observation ceiling. Upload payload completed in 20.620559 seconds; download plus client integrity verification took 13.695392 seconds. Completion request through first completed status took 12.814006 seconds (queue, assembly, validation, commit and polling combined). The analogous 256 MiB completion observation was 5.336799 seconds. These are not isolated assembly CPU measurements.

During 1,000 live updates over 21.762758 seconds, [21 runtime observations](evidence/transfer-runtime-summary-20261202.json) recorded exactly 9 timers before/during/after. Handles were 808 before, 806 while the stalled connection remained open and 802 after disconnect. Private memory was 54,489,088→56,344,576 bytes; last-GC committed memory ranged 17,936,384…23,793,664 bytes. Final active/waiting/outstanding counts were zero and tracked temporary files were empty. These observations support convergence for this finite test. [Collector lifecycle](evidence/transfer-runtime-counter-session-20261202.json) records exit 0 without forced termination and only the initial process before intentional crash/restart.

Whole-run sampled peaks were 176,566,272 working-set bytes, 80,728,064 private bytes, 895 handles and 2,145,910,784 tracked temporary bytes during 1 GiB assembly. ASP.NET and legacy DataPath temporary peaks were zero. Part-plus-assembly staging approaches 2N on disk; content is streamed rather than held as a 1 GiB managed array. Twenty short uploads and fifty short downloads also passed; their small payloads do not measure sustained high-rate performance. Allocation observations are normalized bytes/second, not an exact cumulative total.

The final proxy used pinned frontend HTTPS HTTP/1.1 and HTTP/2 plus verified upstream HTTPS/SNI, trusted loopback forwarding and buffering off. Its low-rate upload took 17.162321 seconds (transport serialization 13.175095 seconds); 8,929,959 granted bytes stayed below 9,084,793. No request/response spool bytes were observed at 20 ms sampling. An occupied-slot probe received 429 with zero request body sent. This selected Windows portable Nginx profile does not verify Linux Nginx, IIS/ARR or WAN wire shaping.

The scheduler's gross-grant bound is integrated configured rate plus `max(1,floor(rate/10))` burst bytes. Empirical static tests use the complete before/after statistics observation interval, that burst and declared starting outstanding grants, without a broad percentage tolerance. Unused/partial/EOF grants remain charged; stale completion cannot manufacture credit. Dynamic-rate tests use successive observed windows and deterministic integrated-rate tests independently establish the strict scheduler invariant.

The recorded representative matrix includes 512 KiB/s and 5/50 MiB/s uploads, 512 KiB/s and 10/100 MiB/s downloads; one/four and 20-upload/50-download concurrency; 128 MiB ordinary and 256 MiB/1 GiB resumable content; direct HTTP/1.1 and HTTP/2 plus Nginx. SHA256 and lengths are checked incrementally. Slow/stalled/disconnected clients, concurrency downsize, independent direction budgets and 1000 live atomic updates are exercised. The matrix is representative, not every Cartesian combination or a long-duration soak.

## Performance comparison

| Metric | Before | After | Interpretation |
|---|---:|---:|---|
| 256 MiB staging wall time, median of 3 | 0.904944 s | 0.897468 s | Similar warm-cache local throughput |
| Staging throughput | 282.9 MiB/s | 285.2 MiB/s | About +0.8%; no large speedup claim |
| Staging managed allocations, independent median | 2,313,360 B | 225,904 B | About 90.2% lower for this microbenchmark |
| Staging CPU, independent median | 1.328 s | 1.219 s | Includes sampler/instrumentation |
| Algorithmic source reads / stage writes | 512 / 256 MiB | 256 / 256 MiB | Logical quantities; physical device I/O unavailable |
| 8 MiB upload at 512 KiB/s, historical P3 comparison | 551,563 B/s | 485,436 B/s | Old excessive burst vs corrected enforcement; whole-operation measurement |
| Four 32 MiB downloads at 10 MiB/s, historical P3 comparison | 11,278,399 B/s | 10,444,269 B/s | Near configured aggregate limit; one run per checkpoint |
| Peak memory | Historical runs are recorded | Final operational peak recorded separately | No matched isolated before/after process-memory baseline |
| Physical disk reads/writes | Unavailable | Unavailable | No physical-device trace/cache flush/elevated collector |
| Total temporary storage consumption | Historical sampler omitted DataPath temporary files | Final sampler includes stage/parts/assembly/DataPath temporary files | Historical totals are incomplete; part+assembly peak can approach 2N |
| Standalone hash overhead | Included in copy+hash benchmark | Hashing included in staging; operational counter reports actual work | Do not invent an isolated before/after hash-only duration |
| Multipart assembly duration | No matched measured baseline | Final completion observation plus merge counter available | Client polling/queue/commit is distinct from local merge duration |

See [methodology, six buffer sizes and caveats](storage-performance.md), [raw before](evidence/storage-buffers-before-20261202.json), [raw after](evidence/storage-buffers-after-20261202.json), and [historical transfer table](evidence/transfer-throughput-comparison-20261202.csv). Warm cache, repeated input seed, ordered pool retention and only three staging repetitions limit generalization. Different TempPath/DataPath filesystems require a bounded extra publication copy; this was functionally tested, not benchmarked.

## Build and test results

Authoritative commands and outputs:

| Command / check | Result | Evidence |
|---|---|---|
| `dotnet test FSCStorage.slnx -c Release` | Exit 0; 501 passed, 0 failed, 2 skipped; total 503, 58 seconds | [full test log](evidence/final-tests-20261202.txt) |
| `dotnet build FSCStorage.slnx -c Release` | Exit 1; 0 warnings; exactly WIX7015 | [full build log](evidence/final-build-20261202.txt) |
| Nested Windows server/admin/helper self-contained publish | Produced win-x64 artifacts before WiX failure | same required build output |
| `dotnet publish SCP.StorageFSC/scp.filestorage.csproj -c Release -r linux-x64 --self-contained true -o publish/linux-x64 /p:PublishSingleFile=false /p:BuildingMsi=true` | Exit 0; cross-publish only | [Linux publish log](evidence/final-linux-publish-20261202.txt) |
| `dotnet list FSCStorage.slnx package --vulnerable --include-transitive` | No known vulnerable packages reported for all seven projects by configured feeds | [dependency audit](evidence/dependency-audit-20261202.txt) |
| Native cross-volume publication | Pass, 524,305 bytes, SHA256 equal, no siblings remaining | [result](evidence/storage-cross-volume-20261202.json), [reproducible harness](../../scripts/StoragePublicationVerification/README.md) |
| Final published direct HTTPS | 28 passed, 0 failed; includes 1 GiB, HTTP/2, 1000 updates and crash/restart | [network evidence](evidence/transfer-operational-20261202.json) |
| Final selected Nginx HTTPS profile | 7 passed, 0 failed | [proxy evidence](evidence/transfer-proxy-20261202.json) |
| Published browser smoke | 11 checks passed; zero page errors; one polling stream | [browser evidence](evidence/ui-20261202/result.json) |
| Required UT-01–30 / IT-01–33 | Mapped to actual methods and evidence, including boundaries | [coverage inventory](file-transfer-acceptance-matrix.md) |

The final browser smoke run checks eleven behaviors through headless Chrome against a real published private fixture: two Radzen charts, actual UTC axis labels, one aggregate polling stream without overlap, 60/300-second window and 1/2-second refresh controls, polling cancellation on navigation, no long GUIDs on monitoring, exact 0.5 MiB/s persistence, accessible icon action, responsive mobile sidebar/layout and rendered byte suffixes. It reports zero page errors. [Result](evidence/ui-20261202/result.json), [bundle identity](evidence/ui-20261202/binary.json), [desktop transfers](evidence/ui-20261202/transfers-desktop.png), [desktop settings](evidence/ui-20261202/settings-desktop.png), [mobile settings](evidence/ui-20261202/settings-mobile.png), and [reproduction tool](../../scripts/UiVerification/README.md). The suite includes the UTC behavior correction; the later suffix-only markup correction is covered by this browser run and the required full build.

The two Windows skips are `SecretKeyDirectory_IsPrivateOnLinux` and `LinuxProbe_QueriesExistingNestedDirectory`. They require an executing Linux host; equivalent Windows ACL/probe checks pass. They remain unverified on Linux rather than silently counted as passed. Failed red regression runs are retained as defect evidence, not included in final passing totals.

Stage commits: inherited baseline `f44962d`; phase 0 `3f3e146`; P1 `f2527f8`; P2 `3df2916`; P3 `ef86b6e`; P4 is the commit containing this report. No push/merge was requested or performed.

## Remaining limitations

1. **MSI external prerequisite:** exact error: `WIX7015: You must accept the Open Source Maintenance Fee (OSMF) EULA to use WiX Toolset v7`. Reproduce with the required full build. The earlier parallel nested-publish race was fixed with project dependency ordering; the remaining error is the actual license prerequisite, not a compiler failure. Appropriate project/license-owner acceptance and a suitable build environment are required. No EULA acceptance was supplied. [WiX prerequisite](https://wixtoolset.org/osmf/) is the link printed by the toolchain.
2. **Deployment:** no installed WSL distribution or exposed container/VM CLI, and the Windows token is not elevated. Linux execution/native libraries/systemd, Windows Service clean install/restart, MSI clean install/upgrade/uninstall and installed-data preservation are not proven. Configuration/schema migration and crash restart are tested using actual application/SQLite fixture processes, not an installed MSI upgrade. See [environment facts](evidence/deployment-environment-20261202.json).
3. **Installer transport:** MSI secret properties/deferred command logging are hidden and generated files have protected ACLs, but the helper still receives certificate passwords through elevated-process arguments. An administrator capable of inspecting that process can observe them. This residual local installer boundary is documented in [TLS and secret transport](../transport-security.md); installed behavior is unverified while MSI is blocked.
4. **Scope:** budgets, content stripes and multipart gates are process-local. Do not run multiple writers sharing one storage/database and infer cluster-wide admission, locking or bandwidth. A future distributed admission/budget/content-lock coordinator would need explicit ownership, fencing and recovery semantics; no unnecessary Redis/distributed dependency was introduced.
5. **Durability/cleanup:** physical-first publication can leave an orphan after metadata failure. Startup/aged managed recovery is deliberately conservative; a sudden power-loss/fsync guarantee is not implemented. Retained multipart parts and private stage gauges are different lifecycles. Diagnostics are cached, and initial integrity is unknown until checked.
6. **Compatibility:** existing download ranges remain disabled; no compression/decompression implementation was invented. Lowering multipart part-size policy can reject subsequent parts of older sessions; coordinate with active clients. Ordinary upload remains capped at 128 MiB. No guessed Retry-After or unsafe ordinary POST replay is added.
7. **Measurement limits:** loopback Windows test load, representative rates/concurrency and finite stress duration do not prove internet WAN behavior, every reverse proxy, long soak stability or physical NIC/disk limits. Runtime allocation rates, GC committed size, private bytes and working set are distinct. No historical managed-runtime counter baseline exists.

## Final acceptance

```text
P1 — Critical Transfer Control: GO
P2 — Settings and API Correctness: GO
P3 — Storage Performance Optimization: GO
P4 — Operational Readiness: NO-GO

Overall Production Release: NO-GO
```

P1–P3 decisions rely on the combined unit, actual SQLite/filesystem, real-network, restart and measured benchmark evidence. Monitoring implementation alone does not satisfy P4: the blocked MSI and unverified supported-platform/service installation gates prevent production acceptance. Resolve those environment/prerequisite gates and execute their actual lifecycle checks before changing the release decision.
