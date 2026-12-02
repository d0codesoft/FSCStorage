# Streaming File Transfer Control Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** Implement and verify P1–P4 of the supplied transfer-control specification, preserving storage and security compatibility.

**Architecture:** Stable singleton admission counters and independent monotonic upload/download budgets control HTTP body streaming. Fully validated staged content enters transactional storage; versioned configuration snapshots publish through a serialized coordinator. Aggregate diagnostics feed admin monitoring and bounded metrics.

**Tech Stack:** .NET 11, ASP.NET Core, Blazor/Radzen, Dapper, SQLite, WiX 7.0.1, xUnit, real Kestrel HTTPS.

**Spec:** `docs/file-transfer/specification.md`

## Global Constraints

- `.NET 11 / net11.0`; Dapper only; SQL stays in repositories.
- SQLite GUIDs use existing BLOB(16) handlers; UTC only and versioned schema migrations.
- Preserve tenant isolation, token permissions and admin boundaries; no plaintext secrets in logs.
- Preserve filesystem streaming and existing stored data; Windows/Linux configuration and publish behavior stay aligned.
- Defaults: 4 uploads, 20 downloads, 52428800 upload B/s, 104857600 download B/s.
- Shared bandwidth: 100 ms burst, maximum 64 KiB reservation; no reset on live changes.
- Full build: `dotnet build FSCStorage.slnx -c Release`; full tests: `dotnet test FSCStorage.slnx -c Release`.
- No EULA acceptance or fabricated platform/network/deployment evidence. A blocked MSI leaves P4 and overall acceptance NO-GO.
- Commit separately: baseline/phase 0, P1, P2, P3, P4. Do not push.

## Review Focus

- Metadata after the file and malformed final boundaries must never publish partially validated content (task 2).
- Partial reads, cancellation and stale reservations must not create bandwidth credit (task 1).
- Concurrent configuration writers and publication failure must retain recoverable persisted/applied revisions (task 3).
- Replacing an external key with identical content must not inflate references (task 4).
- Client/proxy buffering and unsupported operating environments must not be described as measured wire throttling (task 5).

### Task 0: Baseline and defect evidence

Files: `docs/testing/evidence/transfer-baseline-20261202.json`, `docs/testing/file-transfer-performance-baseline.md`, `scripts/TransferVerification/*`, this plan and specification.

- [x] Independently run baseline tests: 198 passed, one Linux-only test skipped.
- [x] Reproduce buffered upload rejection and settings-reset admission with real HTTPS.
- [x] Capture inherited security/UI/net11 changes separately: `f44962d`.
- [x] Record full build/installer diagnostic including internal parallel-publish race.
- [x] Commit phase-0 plan and reproducible evidence.

### Task 1: Stable admission and bandwidth core (P1)

Files: `Services/FileTransferLimiter.cs`, `Services/RateLimitedReadStream.cs`, new reservation/lease/snapshot types; `FileTransferLimiterTests.cs` and deterministic scheduler tests.

Interfaces: retain acquire/wait/current settings APIs; add `ReserveUploadAsync(int,CancellationToken)` / `ReserveDownloadAsync(int,CancellationToken)` returning `BandwidthReservation` with `GrantedBytes`, `Complete(int)`, idempotent `Dispose()`. Add optional `TimeProvider` constructor parameter. `TransferLimitExceededException` exposes direction/reason and optional known retry time.

- [x] Observe old code admitting a second upload after a no-op update; independent linked-core red reproduction.
- [x] Implement stable direction counters, atomic leases, bounded FIFO scheduling and two owned timers; support positive long rates without int32 conversion.
- [x] Advance old-rate elapsed time before updates and clamp credit without resetting it.
- [x] Charge unused reservations conservatively; distinguish granted, consumed and unused bytes; never mint stale refunds.
- [x] Verify cancellation, partial/zero reads, disposal races, independent directions, long rates, fairness and 1000 updates using injectable monotonic time.

### Task 2: HTTP admission and bounded multipart streaming (P1)

Files: file/multipart controllers, upload resource filters, `Common/StreamingMultipartReader.cs`, `SecurityPermission/DisableFormValueModelBindingAttribute.cs`, new HTTP body/result wrappers, service DTO internal transfer markers; parser/controller/middleware tests.

Interfaces: `StreamingMultipartReader(string temporaryRootPath).ReadAsync(HttpRequest,long,IReadOnlySet<string>,CancellationToken)` returns async-disposable `StreamingMultipartFile` with path/name/type/size/fields; `StreamingMultipartException.StatusCode` is 400 or 413. Controller acquires a shared lease before wrapping request body; trusted internal request flags avoid service double counting. Download result wraps response writes while holding its slot through completion.

- [x] Add regression tests for no form-binding parameters, occupied-slot no-read, metadata before/after file, chunked input, malformed trailers, caps, cancellation and disposal.
- [x] Remove IFormFile/form binding from every HTTP content upload and disable form value providers.
- [x] Authorize tenant/token and validate headers before admission; reserve before reading body, including MIME framing.
- [x] Enforce file/request/metadata/header/section/boundary limits and clean all staging on failure.
- [x] Keep alternative service ingestion explicitly controlled; exclude local multipart merge from network accounting.
- [x] Map admission rejection to machine-readable 429; preserve cancellation/413 and integrity errors.
- [x] Verify P1 focused and regression tests, then commit P1 files only.

### Task 3: Atomic configuration, exact UI units and clients (P2)

Files: schema V9, system setting repository/interfaces, typed configuration DTO/controller/service/coordinator, runtime options, `Settings.razor`, UI service/models, CLI/shared retry helpers, SQLite/configuration/UI/SDK tests.

Interfaces: admin GET/PUT `/ui-api/settings/file-transfer`; PUT carries the complete configuration and `ExpectedRevision`; GET includes limits/capabilities, defaults, persisted/applied revisions and status. Repository CAS writes values and revision in one SQLite transaction; conflict returns 409 without modifying edits. Generic managed-key writes are rejected.

- [x] Write actual SQLite migration, rollback/CAS/restart/publication-recovery tests before implementation.
- [x] Keep persisted values exactly; validate the whole configuration before transaction/publication; serialize and reconcile runtime publication.
- [x] Expose one authoritative supported range and capabilities to all entry points.
- [x] Save one complete logical form atomically; decimal B/s, KiB/s, MiB/s, GiB/s conversion retains exact bytes and rejects fractional bytes.
- [x] Verify 512 KiB/s, 0.5/1.25 MiB/s, 1 B/s, MiB+1, boundaries, duplicates and stale edits.
- [x] Verify typed 429, optional Retry-After, streaming downloads and bounded cancellation-aware retry of safe operations only.
- [x] Run P2 regression tests and commit P2 separately.

### Task 4: Single-pass staged storage and transactional links (P3)

Files: trusted staged artifact/pooled copying, `FileStorageService`, multipart part/assembly services, transactional storage repository, consistency/orphan cleanup, SQLite/storage tests and benchmark harness.

Interfaces: internal trusted staged artifact owns path, byte size, uppercase SHA256/CRC32 and a bounded shared detection sample. Public path ingestion hashes untrusted content; only internal verified staging can supply digests. Repository transaction registers content, tenant link/external key/refcount deltas and multipart completion coherently.

- [x] Reproduce identical external-key reference leak, concurrent dedup race, missing multipart tenant link and masked worker failure.
- [x] Hash SHA256/CRC32 while staging and assembly; verify each part within the same pass; reuse the detection sample.
- [x] Pool and clear buffers on all paths; benchmark 16/32/64/128/256 KiB and 1 MiB independently from network quantum.
- [x] Publish physical content before metadata transaction; serialize physical dedup/removal and preserve recoverable failure artifacts.
- [x] Prove concurrent dedup/refcounts, missing physical object, rollback/cancel and cleanup exclusion with real SQLite.
- [x] Measure before/after hashing, merge, dedup, memory, allocations and disk quantities or report unavailable measurements explicitly; commit P3.

### Task 5: Observability and production evidence (P4)

Files: transfer Metrics/sampler/health services, admin monitoring endpoint/page/nav, proxy documentation, network/stress/performance harness and final acceptance report; installer target ordering where required.

Interfaces: one admin aggregate endpoint returns real upload/download snapshots, measured byte deltas, bounded 60s/5m/15m histories, process scope, UTC update time and configuration revision status. Health distinguishes readiness/config/storage/shutdown failures from ordinary occupied capacity.

- [x] Add bounded-cardinality Meter instruments and structured lifecycle logging; no per-chunk logs or identifiers in metric tags.
- [x] Add Radzen diagnostics with measured throughput/configured lines, active/available/excess slots, waiters/outcomes/bytes and revision state; one configurable 1–2 second refresh.
- [x] Verify auth/admin boundaries and health; no synthetic chart data.
- [x] Execute representative real HTTPS concurrency/rate/size matrix, both protocols where supported, dynamic increases/decreases, independent budgets, cancellation/slow clients, pre-body rejection and integrity.
- [x] Execute at least 1000 live updates and record waiters/reservations/timers/handles/memory/temp convergence.
- [x] Publish Windows/Linux; run available platforms, persistence/restart/migration/proxy and MSI build/install/upgrade/uninstall only where possible.
- [x] Run required full build/test commands, final independent review and focused fixes.
- [x] Commit P4 and publish evidence-based report with defect matrix, architecture, bandwidth/performance tables, command counts, limitations and separate P1/P2/P3/P4/overall GO/NO-GO.

## Decisions and progress

- 2026-12-02: Work continues on an isolated feature branch in the existing shared workspace to retain the reproducible local environment and separate stage commits.
- 2026-12-02: Conservative unused reservation charging preserves the explicit gross-grant envelope; actual HTTP bytes are separate. Upload reads request up to 16 KiB; downloads up to 64 KiB.
- 2026-12-02: No guessed Retry-After for a concurrency rejection: transfer completion time is unknown.
- 2026-12-02: Baseline full build encountered installer nested publish output collision (CS2012); retry serialized to distinguish that from WiX licensing.

- 2026-12-02: P1–P4 implementation and all available checks completed; final report records P1/P2/P3 GO, P4 and overall release NO-GO because WIX7015 and supported-platform/service/MSI lifecycle remain blocked. Completed checkboxes mean performed work or documented attempts, never invented deployment success.
