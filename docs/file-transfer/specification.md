# FSCStorage — Streaming File Transfer Control, Dynamic Bandwidth Management, Storage Optimization & Production Readiness

## 1. Objective

Perform a comprehensive architectural refactoring of the FSCStorage file transfer subsystem to eliminate known transfer-control defects, enforce aggregate bandwidth limits, support safe runtime configuration changes, optimize file-processing performance, and provide production-grade observability and deployment verification.

Repository root:

`E:/project_net/FSCStorage`

The implementation must cover all priorities P1, P2, P3, and P4.

Do not limit the task to analysis, recommendations, or isolated code patches. Implement the required changes, update affected components, execute automated tests, perform real-network verification, and provide a final evidence-based acceptance report.

---

## 2. Known Issues

### P1 — Upload throttling occurs too late

The existing controllers use buffered `IFormFile` model binding.

ASP.NET Core can consume and buffer the incoming request before the storage service acquires a transfer slot or applies bandwidth restrictions.

The current throttling implementation therefore limits copying previously received data to storage rather than reliably controlling incoming HTTP data consumption.

Affected components include:

- `SCP.StorageFSC/Controllers/FileStorageController.cs`
- `SCP.StorageFSC/Services/FileStorageService.cs`
- Multipart upload controllers and services.

### P1 — Runtime configuration resets active limiter state

`FileTransferLimiter.Update()` replaces the complete limiter bundle.

Consequences:

- Active transfer counters are reset.
- New transfers may exceed configured concurrency limits.
- Previously waiting operations retain old bandwidth budgets.
- New limiters receive a new token budget.
- Retired limiter instances accumulate until application shutdown.

Affected component:

`SCP.StorageFSC/Services/FileTransferLimiter.cs`

### P2 — Incorrect settings representation and partial persistence

The Web Admin settings page:

- Displays binary units using incorrect MB/s labels.
- Truncates fractional MiB/s values.
- Can display 512 KiB/s as zero.
- Allows values rejected by the backend.
- Saves settings through multiple independent API requests.
- Can partially persist settings when a later operation fails.

Affected component:

`scp.filestorage.webui/Pages/Settings.razor`

### P2 — Invalid HTTP error semantics

Concurrency rejection currently uses `IOException`.

The exception can be converted into a generic storage failure and returned as HTTP 500 instead of HTTP 429.

### Existing verification status

The previous audit reported 60 passing targeted tests.

However, the identified failure scenarios were not covered by those tests.

The previous MSI build was blocked by `WIX7015`.

Treat these results as historical information. Reproduce and verify the current repository state independently.

---

# Phase 0 — Repository Audit and Implementation Preparation

Before modifying the architecture, inspect the complete repository.

## 0.1. Identify all affected components

Analyze:

- Standard file upload endpoints.
- Multipart upload initialization, part upload, completion, cancellation, and cleanup.
- Download endpoints.
- Alternative file-content delivery paths.
- FileStorageService and multipart storage services.
- Existing rate-limited streams.
- Authentication and tenant authorization filters.
- Request body consumption and buffering.
- Dependency injection registrations.
- Application configuration providers.
- Runtime settings update mechanisms.
- System settings repositories.
- Database schema and migrations.
- Web Admin models and API clients.
- Public SDKs and consumers.
- Compression and decompression paths.
- Deduplication and reference-count management.
- Background maintenance tasks.
- Deployment and reverse proxy configuration.
- Windows Service and MSI installation projects.
- Existing automated tests.

Trace every file transfer path from the HTTP boundary to physical storage.

## 0.2. Establish the baseline

Record:

- Current build status.
- Existing test results.
- Current upload and download throughput.
- Configured concurrency behavior.
- Current memory allocations.
- Temporary-file usage.
- Disk read and write amplification.
- Existing configuration persistence behavior.
- Current MSI build failure.

Reproduce the known P1 and P2 defects using regression tests before implementing fixes where practical.

## 0.3. Architectural constraints

Preserve:

- Authentication and authorization.
- Tenant isolation.
- API token security.
- File integrity.
- Existing deduplication semantics.
- Reference-count correctness.
- Multipart session integrity.
- File identifiers and external-key behavior.
- Existing supported file formats.
- Existing persisted settings and file data.

Do not introduce a distributed rate-limiting infrastructure unless the existing deployment architecture explicitly requires it.

Existing internal implementations may be replaced when justified.

Preserve public API and SDK compatibility where practical. Document any necessary breaking changes and migration requirements.

Do not introduce unnecessary abstractions, duplicate implementations, or compatibility layers without demonstrated need.

---

# P1 — Critical Transfer-Control Architecture

## P1.1. Centralized File Transfer Control subsystem

Create a unified subsystem responsible for:

- Upload admission.
- Download admission.
- Aggregate upload bandwidth.
- Aggregate download bandwidth.
- Transfer leases.
- Runtime configuration.
- Cancellation.
- Fair bandwidth scheduling.
- Transfer diagnostics.

Suggested architecture:

```text
SCP.StorageFSC/
  FileTransfer/
    Abstractions/
      IFileTransferLimiter.cs
      ITransferAdmissionController.cs
      IBandwidthLimiter.cs

    Concurrency/
      DynamicConcurrencyLimiter.cs
      TransferLease.cs

    Bandwidth/
      DynamicTokenBucket.cs
      BandwidthScheduler.cs

    Streaming/
      RateLimitedUploadStream.cs
      RateLimitedDownloadStream.cs
      StreamingMultipartReader.cs

    Configuration/
      FileTransferLimitSettings.cs
      FileTransferSettingsValidator.cs
      FileTransferSettingsManager.cs

    Exceptions/
      TransferLimitExceededException.cs

    Diagnostics/
      FileTransferMetrics.cs

    FileTransferLimiter.cs
    TransferDirection.cs
```

Treat the proposed structure as an architectural target, not a mandatory file-per-class requirement.

Adapt naming and project placement to the actual solution conventions.

Reuse existing shared projects where appropriate.

Register the central transfer limiter as a singleton per application process.

Maintain separate upload and download state.

Do not create independent bandwidth limiters per request, controller, tenant, file, or transfer session unless explicitly required by an additional policy.

## P1.2. Streaming HTTP uploads

Replace buffered upload processing with streaming request consumption.

Remove `IFormFile` and automatic form model binding from all file-content upload endpoints that require bandwidth control.

Use:

- `HttpRequest.Body` or an appropriate `PipeReader` implementation.
- `MultipartReader` for multipart/form-data.
- Asynchronous stream operations.
- Bounded temporary storage.
- Explicit request and section validation.

Required processing order:

```text
Authentication
    -> Tenant authorization
    -> Request header validation
    -> Upload admission
    -> Rate-limited request body consumption
    -> Streaming multipart parsing
    -> Temporary file processing
    -> Complete request validation
    -> File registration and storage commit
    -> Transfer lease disposal
```

Acquire the upload transfer slot before application-level consumption of the request body.

Audit all middleware, filters, authorization handlers, model binders, antiforgery components, and endpoint filters to ensure that none consumes or buffers the complete body before transfer admission.

Introduce `DisableFormValueModelBindingAttribute` or an equivalent endpoint-level mechanism where required.

Do not call:

- `Request.Form`
- `ReadFormAsync()`
- `EnableBuffering()`
- Other full-body buffering APIs

on protected upload paths unless explicitly justified and proven not to bypass the transfer restrictions.

### Multipart form compatibility

Preserve supported request fields, including:

- File name.
- Content type.
- Category.
- External key.
- Other existing metadata.

Support metadata sections appearing before or after file content.

Do not finalize file registration before the complete multipart request has been validated.

Where metadata appears after the file section, stage the content in bounded temporary storage, complete parsing, and finalize only after successful validation.

### Upload size and validation

Preserve existing upload-size policies.

The current standard upload path uses a 128 MiB file limit. Preserve or intentionally revise this policy only after reviewing the actual configuration and API contracts.

Enforce:

- Maximum request size.
- Maximum file size.
- Maximum section size.
- Maximum section count.
- Maximum header count and length.
- Maximum metadata field size.
- Boundary validation.
- Actual byte counts.
- Valid file names.
- Existing empty-file policy.

Do not rely exclusively on Content-Length.

Support valid chunked requests without Content-Length.

Reject oversized requests with HTTP 413.

Do not allow malformed or incomplete requests to create active file records.

### Upload bandwidth accounting

Apply bandwidth control before reading the next bounded block from the HTTP request body.

Use one documented accounting domain consistently.

Recommended policy:

- Upload bandwidth: HTTP request-body bytes, including multipart framing.
- Download bandwidth: HTTP response-body bytes.

Expose separate file-payload metrics if necessary.

Do not count the same bytes twice.

Remove redundant storage-level bandwidth throttling when the input stream is already protected at the HTTP boundary.

Preserve explicit transfer control for any alternative ingestion path that does not pass through the standard HTTP upload pipeline.

### Cancellation and cleanup

Handle:

- Client disconnect.
- Request cancellation.
- Invalid multipart data.
- Size-limit violations.
- Disk failures.
- Authorization failures.
- Application shutdown.

Release transfer leases and temporary resources on every exit path.

Do not mask cancellation as a generic storage error.

## P1.3. Multipart upload transfer control

Audit and refactor all multipart upload paths.

Distinguish:

1. HTTP multipart/form-data request encoding.
2. Resumable multipart upload sessions containing multiple independently uploaded parts.

Both mechanisms must obey the same aggregate upload bandwidth policy.

For resumable uploads:

- Acquire an upload slot for each active data-transfer request.
- Count concurrent part requests toward the global upload concurrency limit.
- Do not reserve an upload slot for the entire lifetime of an idle multipart session.
- Apply the shared upload byte budget to all parts across all sessions and tenants.
- Prevent concurrent part requests from bypassing transfer limits.
- Preserve multipart ownership and tenant isolation.
- Preserve part validation and completion semantics.
- Preserve retry and cancellation behavior.
- Prevent incomplete parts from being marked as completed.
- Preserve existing part replacement or duplicate-part semantics.

Separate network transfer accounting from local multipart assembly and background storage operations.

Local assembly must not consume a network bandwidth budget unless it performs an actual network transfer covered by the policy.

## P1.4. Dynamic concurrency limiter

Replace the current limiter-bundle replacement architecture.

Implement a stable, thread-safe concurrency controller with:

- Configured permit limit.
- Active permit count.
- Optional rejection counters.
- Idempotent transfer leases.
- Dynamic limit updates.

Required behavior:

| Configuration change | Expected behavior |
|---|---|
| Limit unchanged | Existing state remains unchanged |
| Limit increased | Additional slots become available |
| Limit decreased below active count | Existing transfers continue |
| Active count equals or exceeds new limit | Reject new transfers |
| Active count falls below new limit | Admit new transfers |

Do not terminate active transfers merely because the configured concurrency limit decreases.

Do not reset active counters during configuration updates.

Use an immediate rejection policy initially, consistent with the existing zero-queue concurrency behavior.

Do not introduce an unbounded admission queue.

Any optional queued-admission mode must have explicit capacity, cancellation, timeout, and documented semantics.

### Transfer lease requirements

Transfer leases must:

- Represent exactly one admitted transfer.
- Be safe under concurrent disposal.
- Release capacity exactly once.
- Support asynchronous disposal where required.
- Remain valid across configuration changes.
- Release capacity after failure, cancellation, or normal completion.

Use atomic disposal semantics such as `Interlocked.Exchange`.

Ensure that failed admission does not increment active counters.

Remove `_retiredBundles` and equivalent state-retirement mechanisms that accumulate limiter instances.

## P1.5. Dynamic aggregate bandwidth limiter

Replace the current fixed one-second token-bucket replenishment and limiter-recreation behavior with a continuously configurable shared byte-budget implementation.

A dynamic token bucket or another mathematically equivalent scheduler may be used.

Required properties:

- Independent upload and download budgets.
- Aggregate limits across all active transfers.
- Monotonic time accounting.
- Injectable `TimeProvider`.
- `long` bytes-per-second configuration values.
- Continuous replenishment based on elapsed time.
- Bounded burst capacity.
- Bounded transfer quantum.
- Fair scheduling between active transfers.
- Cancellation-aware waiting.
- Bounded queue and reservation state.
- No busy waiting.
- No per-transfer replenishment timer.
- Safe shutdown.
- No integer overflow.

Initial design targets:

| Parameter | Initial target |
|---|---|
| Burst duration | 100 ms |
| Maximum scheduling quantum | 64 KiB |
| Time source | TimeProvider / monotonic timestamps |
| Scope | Application process |
| Upload and download budgets | Independent |

These values are initial engineering targets. Validate them through benchmarks and adjust only with documented evidence.

Support very low bandwidth values by adapting the scheduling quantum to the available budget.

Do not require a token request larger than the maximum bucket capacity.

### Runtime bandwidth changes

Apply bandwidth updates to existing limiter state.

When changing the rate:

1. Account for elapsed time using the previous rate.
2. Update the configured rate.
3. Calculate the new burst capacity.
4. Clamp available tokens to the new capacity.
5. Preserve existing outstanding reservations and relevant accounting state.
6. Re-evaluate waiting operations using the new rate.

Do not create a new full token bucket.

Do not grant additional burst capacity merely because settings are saved again.

Unchanged settings must not replenish or reset the budget.

Repeated configuration changes must not allow systematic bandwidth-limit bypass.

### Reservation accounting

Reserve a bounded amount of bandwidth before the corresponding read or write operation.

Handle:

- Partial reads.
- End-of-stream.
- Failed reads.
- Failed writes.
- Cancellation.
- Unused reservations.
- Outstanding reservations during rate changes.

Return unused reservations only when safe under the current accounting model.

Prevent stale reservations or delayed refunds from manufacturing additional budget after replenishment or configuration changes.

Bound outstanding granted-but-not-consumed bytes.

Document the relationship between token grants, actual stream consumption, in-flight bytes, and measurable network throughput.

### Fairness

Prevent one large transfer from monopolizing the shared byte budget.

Use FIFO, round-robin, or another bounded and documented fairness policy.

Ensure that a stalled or slow client cannot indefinitely block unrelated transfers.

Do not hold synchronization locks during asynchronous network or disk operations.

Normal bandwidth waiting must not become a storage exception.

### Mathematical acceptance criteria

For a constant configured rate R and burst capacity B, granted byte budgets must satisfy the documented token-bucket envelope:

```text
GrantedBytes(t1, t2) <= R * (t2 - t1) + B
```

For changing rates, use the integral of the configured rate over the measured interval and the applicable initial burst allowance.

Account separately for bounded outstanding reservations and transport buffering when measuring actual HTTP data consumption or wire throughput.

Add deterministic tests proving the selected scheduler's accounting invariants.

## P1.6. Streaming downloads

Audit the existing `RateLimitedReadStream` and all download paths.

Acquire a download slot after authorization and file availability checks but before committing the response headers.

Apply the shared download budget to bounded response data delivery.

Verify that throttling is not bypassed through:

- Physical file results.
- SendFile optimizations.
- Alternative stream APIs.
- Range requests.
- Partial responses.
- Compression middleware.
- Decompression streams.
- Other file-content endpoints.

Preserve existing supported HTTP range semantics.

Avoid introducing unsupported range behavior.

Preserve content type, file name, content disposition, and applicable response headers.

Define whether download accounting measures the final response representation or an earlier application representation.

Ensure the implementation and metrics agree with that definition.

Release download leases when the response completes, fails, is cancelled, or is abandoned.

Do not release the slot immediately after a controller returns an asynchronous file result if the response body is still being transmitted.

Do not attempt to replace HTTP status codes after response headers have been committed.

## P1.7. Deployment-level buffering analysis

Verify actual transfer behavior through Kestrel and supported reverse proxies.

Account for:

- Kestrel request buffers.
- Kestrel response buffers.
- TCP receive and send buffers.
- TLS buffering.
- HTTP/2 flow control.
- Reverse proxy request buffering.
- Reverse proxy response buffering.
- Request-body draining after rejected requests.
- HTTP timeouts.
- Minimum request and response data rates.

For Nginx deployments, evaluate endpoint-specific configuration such as:

```nginx
proxy_http_version 1.1;
proxy_request_buffering off;
proxy_buffering off;
```

Do not change unrelated proxy behavior without justification.

Do not globally disable transport safeguards merely to make throttled tests pass.

Clearly distinguish:

- Application-level HTTP throughput control.
- TCP backpressure.
- Physical network-interface bandwidth control.

Do not claim that an application-level limiter guarantees a strict physical network-interface bandwidth ceiling.

If strict wire-level bandwidth enforcement is required, document appropriate OS-level traffic shaping or network gateway solutions separately.

## P1 acceptance gate

P1 is GO only if:

- All protected upload paths acquire admission before application-level body consumption.
- Standard and resumable multipart uploads share the same upload budget.
- All download paths use the shared download budget.
- Concurrency state survives runtime updates.
- Bandwidth state survives runtime updates.
- Repeated updates cannot create new transfer capacity or reset the byte budget.
- Existing active transfers are preserved during configuration changes.
- All cancellation and failure paths release resources.
- No retired limiter accumulation remains.
- Deterministic scheduler tests and real-network integration tests pass.

---

# P2 — Settings, API, Web Admin and SDK Correctness

## P2.1. Typed transfer configuration

Introduce a canonical configuration model.

Example:

```csharp
public sealed record FileTransferLimitSettings(
    int MaxConcurrentUploads,
    int MaxConcurrentDownloads,
    long UploadBytesPerSecond,
    long DownloadBytesPerSecond);
```

Extend the model only when required by the implemented architecture.

Use bytes per second as the canonical storage and API representation.

Preserve existing defaults:

| Setting | Default |
|---|---:|
| MaxConcurrentUploads | 4 |
| MaxConcurrentDownloads | 20 |
| UploadBytesPerSecond | 52428800 |
| DownloadBytesPerSecond | 104857600 |

Remove unnecessary conversion to `int.MaxValue`-limited bandwidth values.

Define explicit supported minimum and maximum values.

Validate arithmetic operations, scheduling capacity, and time conversions against overflow.

Do not silently interpret zero as unlimited bandwidth.

If unlimited mode is required, introduce an explicit documented configuration option with consistent backend and UI semantics.

## P2.2. Shared validation rules

Implement one authoritative validation policy for:

- Startup configuration.
- Persisted settings.
- Administrative API requests.
- Runtime updates.
- Web Admin.
- SDK configuration models.

The server remains authoritative.

The UI must not accept values that the server will reject under normal circumstances.

Expose validation constraints through shared contracts or a typed settings capability response where practical.

Do not duplicate inconsistent numeric limits across projects.

Validate complete settings snapshots before modifying persistent or runtime state.

Invalid configuration must not result in partial application.

Define explicit startup behavior for invalid persisted settings.

Do not silently fall back to less restrictive values without logging and documenting the selected recovery policy.

## P2.3. Atomic settings API

Introduce a typed administrative settings API.

Suggested endpoints:

```http
GET /api/admin/settings/file-transfer
PUT /api/admin/settings/file-transfer
```

Example update request:

```json
{
  "maxConcurrentUploads": 4,
  "maxConcurrentDownloads": 20,
  "uploadBytesPerSecond": 52428800,
  "downloadBytesPerSecond": 104857600,
  "expectedRevision": 12
}
```

Adapt endpoint naming to existing API conventions.

Required behavior:

1. Authenticate and authorize administrative access.
2. Validate the complete settings snapshot.
3. Validate the expected revision.
4. Persist all related values in one database transaction.
5. Commit the configuration revision.
6. Publish the committed snapshot to runtime transfer control.
7. Return the applied configuration and revision.

Do not save related settings through independent transactions.

Preserve atomicity between the individual configuration values.

### Concurrent administrative updates

Implement optimistic concurrency control.

Use a monotonically increasing revision or an equivalent concurrency mechanism.

Reject stale updates with HTTP 409.

Serialize runtime publication so an older committed revision cannot overwrite a newer applied revision.

### Database and runtime consistency

A database commit and an in-memory limiter update do not form a single ACID transaction.

Implement an explicit recovery mechanism for failures occurring between persistence and runtime publication.

Required behavior:

- Persistence failure leaves runtime settings unchanged.
- Successful publication updates all transfer settings consistently.
- Runtime application is idempotent by revision.
- An already applied revision cannot reset limiter state.
- Interrupted publication can be reconciled from persisted configuration.
- Persisted and applied revisions are observable.
- The API does not report a successful application before the intended runtime state has been applied.

Where consistency cannot immediately be restored, expose the degraded configuration state and use an explicitly documented safe recovery policy.

Do not silently continue with a stale configuration indefinitely.

### Existing generic settings endpoints

Audit existing generic system-setting update endpoints.

Prevent them from bypassing:

- Typed validation.
- Atomic settings persistence.
- Revision checking.
- Runtime configuration publication.

Protect managed configuration keys from unsupported independent modification.

Preserve unrelated generic settings functionality.

### Data migration

Preserve existing configuration values.

If a schema change is required:

- Add a safe migration.
- Initialize the configuration revision.
- Preserve existing values exactly.
- Verify upgrade behavior from an existing installation.

Do not overwrite existing user-configured limits with defaults.

## P2.4. Web Admin refactoring

Refactor:

`scp.filestorage.webui/Pages/Settings.razor`

Update related models, API clients, and reusable components.

Replace incorrect binary-unit labels.

Supported units:

| Unit | Bytes |
|---|---:|
| B/s | 1 |
| KiB/s | 1024 |
| MiB/s | 1048576 |
| GiB/s | 1073741824 |

Optionally display equivalent decimal Mbit/s for administrators configuring network bandwidth.

Use `decimal` or another exact numeric representation for editable unit conversion.

Preserve the canonical integer byte value.

When changing displayed units, do not modify the underlying configured value.

Do not silently truncate or round configured bandwidth values.

If an entered decimal value cannot be represented as a whole number of bytes per second, reject it or apply an explicitly documented rounding policy with visible feedback.

Examples that must work correctly:

- 512 KiB/s.
- 0.5 MiB/s.
- 1.25 MiB/s.
- 1 B/s, if within the supported range.
- 1 MiB/s plus one byte per second.
- Maximum supported bandwidth.
- Values immediately outside the supported range.

Support culture-independent API serialization and correct localized UI number input.

### Proposed settings layout

```text
Settings
  File Transfer Limits
    Max concurrent uploads
    Max concurrent downloads

    Upload bandwidth
      [Value] [Unit]

    Download bandwidth
      [Value] [Unit]

    Effective configuration
      Applied revision
      Configuration scope
      Application status

    [Save] [Reset to defaults]

  Multipart Upload
    Minimum part size
    Maximum part size

  Cleanup
    Existing cleanup settings

  Logging
    Existing logging settings
```

Follow the existing Radzen UI design conventions.

Do not redesign unrelated application pages.

### Atomic save behavior

Separate independently persisted settings groups or implement a full-form transactional batch endpoint.

The File Transfer Limits group must be atomic.

The same rule should be applied to logically related multipart and cleanup settings.

Do not retain a single Save button that silently performs unrelated partially successful updates.

Display:

- Validation errors before saving.
- Save-in-progress state.
- Successful application.
- Applied revision.
- Concurrent-edit conflicts.
- Persisted-versus-applied state when relevant.

Prevent duplicate submissions.

Preserve unsaved user edits when the server rejects an update.

Correct related binary size labels in multipart settings and the system settings display.

## P2.5. HTTP error semantics

Introduce a dedicated admission rejection type or equivalent typed result.

Suggested components:

```text
TransferLimitExceededException
TransferDirection
TransferLimitReason
```

Do not use `IOException` for concurrency rejection.

Map expected errors consistently:

| Condition | HTTP status |
|---|---:|
| Invalid request | 400 |
| Authentication failure | 401 |
| Authorization failure | 403 |
| Missing file | 404 |
| Duplicate or conflicting operation | 409 |
| Settings revision conflict | 409 |
| File/request size exceeded | 413 |
| Upload concurrency exceeded | 429 |
| Download concurrency exceeded | 429 |
| Genuine storage failure | 500 |

Preserve existing `ApiErrorResponse` conventions.

Introduce machine-readable error codes such as:

- `UploadConcurrencyLimitExceeded`
- `DownloadConcurrencyLimitExceeded`
- `SettingsRevisionConflict`
- `FileTooLarge`
- `StorageFailed`

Use centralized error mapping where appropriate.

Ensure storage service catch blocks do not convert typed transfer rejection into generic storage failures.

Normal bandwidth waiting must not generate HTTP 429.

HTTP 429 must be returned before response commitment when admission is rejected.

Support `Retry-After` where appropriate.

Do not advertise a guaranteed slot-release time unless it is actually known.

Do not expose internal exception details or filesystem paths in public error responses.

## P2.6. SDK and client behavior

Audit all existing SDKs and file-transfer consumers.

Implement:

- Streaming uploads without unnecessary full-file buffering.
- Streaming downloads.
- Cancellation propagation.
- Typed handling of HTTP 429.
- Retry-After handling.
- Bounded exponential backoff with jitter.
- Configurable retry limits.
- Clear transfer failure reporting.

Do not automatically retry non-idempotent operations unless their retry safety is established.

A replayable upload stream or explicit stream factory must be available before retrying an upload body.

For resumable multipart uploads, preserve existing session identity and part retry semantics.

Prevent retries from creating duplicate file records, invalid references, or corrupted multipart state.

Avoid unlimited retry loops.

Verify existing API consumers against the refactored implementation.

## P2 acceptance gate

P2 is GO only if:

- Settings values round-trip without precision loss.
- UI and backend validation are consistent.
- Transfer configuration is persisted atomically.
- Runtime publication is revision-aware and recoverable.
- Concurrent updates cannot publish stale settings.
- Generic settings APIs cannot bypass the new invariants.
- HTTP 429 replaces invalid concurrency-related HTTP 500 responses.
- SDK retry behavior is bounded and safe.
- Existing persisted configuration is preserved during upgrade.
- All relevant API, SDK, persistence, and UI tests pass.

---

# P3 — Storage Pipeline and Performance Optimization

Implement P3 after P1 and P2 correctness has been established.

Optimize measured bottlenecks without weakening storage integrity or introducing transfer-control bypasses.

## P3.1. Single-pass upload processing

The existing pipeline writes incoming content to a temporary file and subsequently reads that file again to calculate SHA-256 and CRC32.

Refactor the pipeline to calculate file hashes during initial streaming.

Target processing flow:

```text
Rate-limited HTTP stream
    -> Bounded read buffer
    -> File size validation
    -> Incremental SHA-256
    -> Incremental CRC32
    -> Temporary file write
    -> Final hash result
    -> Complete request validation
    -> Content type and compression analysis
    -> Deduplication
    -> Physical storage commit
    -> Metadata registration
```

Use appropriate .NET APIs:

- `IncrementalHash`.
- `System.IO.Hashing.Crc32`.
- `ArrayPool<byte>`.
- `Memory<byte>`.
- `ReadOnlyMemory<byte>`.
- Asynchronous `FileStream` operations.

Introduce a typed staged-file result where appropriate.

Example:

```csharp
public sealed record StagedFileResult(
    string TemporaryPath,
    long FileSize,
    string Sha256,
    string Crc32);
```

Treat staged results as trusted internal pipeline artifacts.

Do not allow external callers to provide unverified hashes that bypass file integrity validation.

Preserve exact existing hash representation, casing, CRC byte ordering, and deduplication compatibility.

Verify that files processed by the old and new implementations produce identical hashes.

Avoid an unnecessary second full-file read solely for hash calculation.

## P3.2. Unified staging pipeline

Consolidate common file-staging operations.

Suggested responsibilities:

```text
IFileStagingService
FileStagingService
StagedFileResult
FileHashAccumulator
FileStorageCommitService
```

Create only abstractions that improve testability, ownership, or reuse.

Reuse the staging pipeline for:

- Standard uploads.
- Multipart part uploads.
- Multipart completion where appropriate.
- Existing alternative ingestion paths.

Separate:

- Network transfer control.
- Temporary file staging.
- File integrity calculation.
- Content inspection.
- Storage commit.
- Metadata persistence.

Do not place HTTP-specific dependencies inside general-purpose hashing or physical storage components.

Define clear ownership of temporary files and transfer leases.

## P3.3. Buffer and memory optimization

Analyze current buffer allocations.

The existing standard storage copy path allocates a 1 MiB buffer for each operation.

Replace avoidable repeated allocations with pooled buffers.

Requirements:

- Return rented buffers in every success and failure path.
- Do not expose buffer contents to another tenant.
- Clear sensitive data when required by the selected buffer-ownership policy.
- Avoid unnecessary stream-to-array conversions.
- Avoid complete-file `MemoryStream` buffering.
- Avoid unnecessary synchronous blocking.
- Avoid repeated Large Object Heap allocations.
- Bound memory consumption as concurrency increases.

Separate the network scheduling quantum from the optimal physical file I/O buffer size.

Do not assume one fixed buffer size is optimal for all stages.

Benchmark representative sizes, for example:

- 16 KiB.
- 32 KiB.
- 64 KiB.
- 128 KiB.
- 256 KiB.
- 1 MiB.

Choose defaults based on measured throughput, allocation pressure, and fairness.

Do not sacrifice correctness merely to maximize throughput.

## P3.4. Multipart assembly optimization

Analyze the existing multipart completion pipeline.

Identify:

- Repeated part reads.
- Repeated full-file copies.
- Intermediate file creation.
- Redundant hash calculations.
- Excessive memory allocations.
- Unnecessary disk synchronization.

Optimize multipart assembly using sequential asynchronous streaming where possible.

Compute the complete-file SHA-256 and CRC32 while assembling parts in the correct order.

Do not assume that complete-file SHA-256 can be derived by simply concatenating or combining independent part hashes.

Preserve:

- Part ordering.
- Expected part count.
- Total size validation.
- Session ownership.
- Retry behavior.
- Completion idempotency.
- Existing part integrity checks.
- Cleanup semantics.

Avoid a subsequent complete-file reread solely to calculate hashes if the hashes have already been calculated during verified assembly.

Evaluate whether temporary assembly files can be eliminated or reduced.

Do not remove necessary staging boundaries that protect against incomplete multipart commits.

## P3.5. Content inspection and compression optimization

Analyze:

- `FileContentTypeDetector`.
- `FileCompressionDetector`.
- Compression background tasks.
- Decompression on download.

Identify duplicated file reads and unnecessary allocations.

Where justified:

- Reuse bounded content samples.
- Avoid repeated reads of identical header data.
- Combine compatible detection stages.
- Avoid unnecessary inspection of content already classified by trusted internal processing.

Preserve existing content-type detection and compression decisions.

Do not trust a client-provided MIME type as proof of actual file format.

Do not change compression policies without compatibility and performance verification.

Preserve decompression safety and bounded resource usage.

## P3.6. Deduplication and storage integrity

Audit storage commit behavior, including concurrent uploads of identical content.

Verify:

- Existing SHA-256 and CRC32 matching.
- File-size consistency.
- Physical path construction.
- Concurrent file registration.
- Existing-file reuse.
- Reference-count updates.
- External-key replacement behavior.
- Deletion and orphan cleanup.

Ensure deduplication remains correct under concurrent uploads.

Prevent duplicate physical storage where existing deduplication semantics require uniqueness.

Prevent incorrect reference-count changes when an external key is updated to reference the same stored file.

Review failure windows between:

- Physical file creation.
- Database insertion.
- Tenant-file registration.
- Reference-count updates.
- Old-reference removal.

A database transaction does not automatically make filesystem operations transactional.

Use the existing recovery mechanism or introduce a justified recoverable commit strategy.

Preserve or improve crash consistency.

Prevent active file records from pointing to missing or incomplete content.

Prevent failed uploads from leaving permanently leaked temporary files or references.

If an additional storage-integrity defect is discovered, add a focused regression test and document the corrective change.

Do not undertake unrelated database redesign.

## P3.7. Temporary storage lifecycle

Implement or improve explicit temporary-file ownership.

Requirements:

- Unique temporary paths.
- Safe file creation.
- No directory traversal.
- No reuse of untrusted client file names as temporary paths.
- Cleanup after failed or cancelled transfers.
- Cleanup of abandoned multipart artifacts.
- Startup recovery for stale temporary files where appropriate.
- Safe interaction with background cleanup tasks.
- Protection against deleting files currently used by active transfers.

Do not allow background cleanup to race with active multipart assembly or file commit.

Document recovery behavior after process termination.

## P3.8. Performance measurement

Compare the baseline and optimized pipeline.

Measure:

- End-to-end upload throughput.
- End-to-end download throughput.
- CPU utilization.
- Managed allocations.
- Garbage collection activity.
- Peak managed memory.
- Process working set.
- Temporary storage consumption.
- Physical disk reads.
- Physical disk writes.
- Hashing duration.
- Multipart assembly duration.
- Deduplication performance.

Use representative files:

- Small files.
- Medium files.
- Files near the standard upload size limit.
- Large multipart files.
- Compressible content.
- Incompressible content.
- Duplicate content.

Include representative concurrency levels.

Separate bandwidth-limited scenarios from unconstrained or high-limit storage benchmarks.

Otherwise, a configured bandwidth limit may hide storage-processing improvements.

Suggested engineering goals:

- Eliminate the redundant full-file hashing read for standard uploads.
- Eliminate redundant full-file hashing reads after multipart assembly.
- Reduce avoidable managed allocations.
- Bound memory usage independently of individual file size.
- Reduce unnecessary temporary-file copies.
- Avoid significant regression in existing small-file performance.
- Maintain bandwidth-control correctness under load.

Do not claim a specific percentage improvement without measurement.

Record actual before-and-after results.

## P3 acceptance gate

P3 is GO only if:

- Upload processing calculates required hashes during initial staging.
- Multipart completion avoids unnecessary full-file hash rereads.
- Existing hash values remain compatible.
- File integrity and deduplication regression tests pass.
- Buffer ownership is safe.
- Memory usage remains bounded.
- Temporary-file cleanup is correct.
- Storage commit and recovery invariants are preserved.
- Measured performance results demonstrate the intended improvements or justify retained implementation choices.

---

# P4 — Observability, Operational Verification and Production Readiness

## P4.1. Transfer metrics

Implement centralized metrics using `System.Diagnostics.Metrics`.

Reuse existing observability infrastructure where available.

Support OpenTelemetry integration where appropriate.

Suggested metrics:

| Metric | Type |
|---|---|
| `fsc.transfer.active` | Gauge |
| `fsc.transfer.concurrency.limit` | Gauge |
| `fsc.transfer.bytes` | Counter |
| `fsc.transfer.payload.bytes` | Counter |
| `fsc.transfer.bandwidth.limit` | Gauge |
| `fsc.transfer.admitted` | Counter |
| `fsc.transfer.rejected` | Counter |
| `fsc.transfer.completed` | Counter |
| `fsc.transfer.failed` | Counter |
| `fsc.transfer.cancelled` | Counter |
| `fsc.transfer.waiting` | Gauge |
| `fsc.transfer.throttle.duration` | Histogram |
| `fsc.transfer.duration` | Histogram |
| `fsc.transfer.settings.persisted_revision` | Gauge |
| `fsc.transfer.settings.applied_revision` | Gauge |
| `fsc.storage.staging.duration` | Histogram |
| `fsc.storage.hashing.duration` | Histogram |
| `fsc.storage.multipart.assembly.duration` | Histogram |
| `fsc.storage.deduplicated` | Counter |
| `fsc.storage.temporary.bytes` | Gauge |

Follow existing naming conventions and metric types where justified.

Use bounded attributes such as:

- `direction`
- `operation`
- `result`
- `reason`

Avoid high-cardinality labels containing:

- File UUIDs.
- Tenant UUIDs.
- User IDs.
- API tokens.
- External keys.
- Physical file paths.

Do not expose credentials or sensitive file metadata.

Metrics collection must not become a transfer-processing bottleneck.

## P4.2. Structured logging

Integrate with existing `Microsoft.Extensions.Logging` and configured logging providers.

Add structured events for:

- Transfer admission.
- Concurrency rejection.
- Transfer completion.
- Transfer cancellation.
- Storage failure.
- Settings validation failure.
- Configuration revision publication.
- Runtime configuration mismatch.
- Multipart assembly failure.
- Temporary-file cleanup failure.
- Recovery after interrupted configuration publication.

Avoid logging each transferred block.

Do not generate excessive logs for normal bandwidth waiting.

Use appropriate log levels.

Preserve existing correlation and trace identifiers.

## P4.3. Web Admin File Transfer Statistics

Add a File Transfer Statistics section or dedicated monitoring page.

Follow existing Web Admin and Radzen design conventions.

Display independently for upload and download:

- Current measured throughput.
- Configured bandwidth limit.
- Active transfer count.
- Configured concurrency limit.
- Available slots.
- Transfers above the newly reduced concurrency limit.
- Waiting transfers.
- Rejected transfer count.
- Completed transfers.
- Failed transfers.
- Cancelled transfers.
- Transferred byte totals.

Display configuration diagnostics:

- Persisted settings revision.
- Applied settings revision.
- Runtime configuration status.
- Throttling scope.
- Last configuration update time.

Provide historical throughput charts with configured limit lines.

Suggested intervals:

- Last 60 seconds.
- Last 5 minutes.
- Last 15 minutes.

Use bounded history retention.

Reuse existing monitoring infrastructure if available.

Do not introduce a mandatory external time-series database solely for this feature.

Use a bounded in-memory history or an existing telemetry backend.

Make data refresh asynchronous and configurable.

An initial refresh interval of 1–2 seconds may be evaluated against operational overhead.

Do not issue one request per individual metric.

Prefer one aggregated administrative statistics endpoint.

Example:

```http
GET /api/admin/file-transfer/statistics
```

The response should distinguish:

- Current configuration.
- Current runtime state.
- Rolling throughput.
- Cumulative counters.
- Sampling timestamp.
- Process lifetime or measurement scope.

Do not display synthetic data as real server statistics.

## P4.4. Health and configuration diagnostics

Integrate transfer subsystem diagnostics with existing health-check infrastructure.

Detect:

- Invalid configuration.
- Failed configuration publication.
- Persisted/applied revision mismatch.
- Scheduler shutdown or failure.
- Unexpected transfer state.
- Temporary storage exhaustion where detectable.

Normal bandwidth waiting or reaching the configured concurrency limit must not mark the application unhealthy.

Distinguish liveness, readiness, and diagnostic degradation.

Do not restart the application simply because all transfer slots are occupied.

## P4.5. Deterministic unit tests

Use an injectable `TimeProvider` for deterministic scheduling tests.

Avoid real-time sleeps in limiter unit tests where possible.

Required scenarios:

| ID | Scenario |
|---|---|
| UT-01 | Upload admission within configured limit |
| UT-02 | Download admission within configured limit |
| UT-03 | Admission rejected at capacity |
| UT-04 | Independent upload and download state |
| UT-05 | Concurrency increase during active transfers |
| UT-06 | Concurrency decrease during active transfers |
| UT-07 | No-op configuration update |
| UT-08 | Repeated configuration updates |
| UT-09 | Concurrent update and admission |
| UT-10 | Concurrent update and lease release |
| UT-11 | Idempotent lease disposal |
| UT-12 | Cancellation while waiting for bandwidth |
| UT-13 | Partial stream reads |
| UT-14 | End-of-stream reservation handling |
| UT-15 | Failed read/write reservation handling |
| UT-16 | Constant-rate bandwidth envelope |
| UT-17 | Dynamic bandwidth increase |
| UT-18 | Dynamic bandwidth decrease |
| UT-19 | Burst-capacity change |
| UT-20 | Fair scheduling |
| UT-21 | Very low bandwidth |
| UT-22 | Maximum supported bandwidth |
| UT-23 | Integer overflow prevention |
| UT-24 | Outstanding reservations during updates |
| UT-25 | Stale reservation refunds |
| UT-26 | Scheduler shutdown |
| UT-27 | Invalid configuration |
| UT-28 | Configuration revision ordering |
| UT-29 | Exact unit conversion |
| UT-30 | Repeated updates without resource accumulation |

Add randomized or property-based tests for scheduler invariants if justified.

## P4.6. Integration tests

Test actual application components and persistence mechanisms.

Required scenarios:

| ID | Scenario |
|---|---|
| IT-01 | Unauthorized upload does not acquire a slot |
| IT-02 | Unauthorized download does not acquire a slot |
| IT-03 | Admission occurs before application body consumption |
| IT-04 | Upload rejection returns HTTP 429 |
| IT-05 | Download rejection returns HTTP 429 |
| IT-06 | Oversized upload returns HTTP 413 |
| IT-07 | Chunked upload without Content-Length |
| IT-08 | Multipart metadata before file |
| IT-09 | Multipart metadata after file |
| IT-10 | Malformed multipart request |
| IT-11 | Interrupted upload |
| IT-12 | Interrupted download |
| IT-13 | Parallel multipart part uploads |
| IT-14 | Multipart completion and retry |
| IT-15 | Multipart ownership isolation |
| IT-16 | Tenant isolation |
| IT-17 | Storage failure and cleanup |
| IT-18 | Download range handling where supported |
| IT-19 | Atomic settings persistence |
| IT-20 | Settings database transaction rollback |
| IT-21 | Concurrent settings updates |
| IT-22 | Stale revision rejection |
| IT-23 | Interrupted runtime publication |
| IT-24 | Configuration recovery after restart |
| IT-25 | Generic settings API bypass prevention |
| IT-26 | Exact settings round-trip |
| IT-27 | Single-pass hashing compatibility |
| IT-28 | Concurrent duplicate uploads |
| IT-29 | External-key replacement |
| IT-30 | Temporary-file cleanup |
| IT-31 | Storage commit recovery |
| IT-32 | SDK safe retry behavior |
| IT-33 | Upgrade from existing settings and storage data |

Use the actual supported database provider for transaction and concurrency verification.

Do not use only mocks to prove transactional correctness.

## P4.7. Real-network bandwidth testing

Tests using only ASP.NET Core TestServer are insufficient.

Run real-network integration tests using actual Kestrel listeners and HTTP clients.

Verify HTTPS and applicable protocol versions.

Test supported reverse proxy deployments where available.

### Test matrix

| Parameter | Representative values |
|---|---|
| Upload limits | 512 KiB/s, 5 MiB/s, 50 MiB/s |
| Download limits | 512 KiB/s, 10 MiB/s, 100 MiB/s |
| Upload concurrency | 1, 4, 20 |
| Download concurrency | 1, 20, 50 |
| Standard file sizes | Small, 32 MiB, 128 MiB where supported |
| Multipart file sizes | 256 MiB, 1 GiB or larger where practical |
| HTTP protocols | HTTP/1.1, HTTP/2 where supported |
| Transport | HTTP where applicable, HTTPS |
| Clients | Fast, slow, disconnected, stalled |
| Configuration | Static and dynamically updated |
| Deployment | Direct Kestrel and supported reverse proxy |

Select representative combinations.

Do not execute an unnecessary full Cartesian product.

Use shorter test windows and smaller files for low-bandwidth scenarios where sufficient to prove correctness.

### Mandatory real-network scenarios

Verify:

1. One upload reaches the configured rate when network and storage permit.
2. Multiple uploads share the same aggregate upload budget.
3. Multiple downloads share the same aggregate download budget.
4. Upload and download budgets operate independently.
5. Parallel multipart requests cannot bypass the global upload budget.
6. Runtime speed reduction affects active transfers.
7. Runtime speed increase affects active transfers.
8. Runtime concurrency reduction does not interrupt existing transfers.
9. Repeated settings updates do not reset transfer limits.
10. Cancelled requests release capacity.
11. Slow clients do not indefinitely block unrelated transfers.
12. Rejected uploads do not trigger full application-level request buffering.
13. Reverse proxy buffering does not invalidate the documented deployment guarantees.
14. Existing transfers complete correctly after configuration changes.

### Measurement requirements

Measure independently:

- Scheduler-granted bytes.
- HTTP body bytes consumed or produced.
- File-payload bytes.
- Client-observed throughput.
- Physical wire throughput when available.

Do not treat these measurements as interchangeable.

Report:

- Configured rate.
- Actual aggregate throughput.
- Burst capacity.
- Outstanding reservation allowance.
- Relevant transport buffering.
- Test duration.
- Measurement window.
- Protocol.
- Concurrency.
- Hardware and storage constraints.

Validate deterministic budget invariants separately from empirical throughput.

Do not fail a bandwidth-limit test merely because the available disk or network cannot achieve the configured maximum.

Do not use a broad arbitrary tolerance to hide systematic overspeed.

Any empirical tolerance must be justified by bounded burst, outstanding reservations, transport buffering, timer precision, and measurement uncertainty.

## P4.8. Stress and resource-leak testing

Perform repeated and concurrent operations involving:

- Upload and download.
- Configuration updates.
- Transfer cancellation.
- Multipart initialization and completion.
- Invalid requests.
- Admission rejection.
- Storage failure.

Execute at least 1000 repeated runtime configuration updates while transfers are active, or an equivalent stress test that proves state continuity and resource stability.

Monitor:

- Active transfer counters.
- Pending bandwidth operations.
- Outstanding reservations.
- Timer count where observable.
- Open streams.
- File handles.
- Managed memory.
- Temporary files.
- Task completion.
- Scheduler state.

Verify that resources return to expected baseline levels after all operations complete.

Ensure repeated updates do not accumulate retired limiter objects.

Do not rely solely on garbage collection to release operating-system resources.

## P4.9. Deployment and restart verification

Verify supported application deployment modes.

Inspect:

- Application startup configuration.
- Windows Service hosting where present.
- Linux hosting where supported.
- Reverse proxy configuration.
- TLS.
- Application restart.
- Configuration persistence.
- Database migration.
- Temporary-file recovery.

Verify that effective configuration is restored after restart.

Document that transfer counters reset after process restart because previous connections no longer exist.

Do not confuse process restart with live configuration updates.

For multiple application instances, document that the implemented bandwidth budget is per process unless a distributed coordinator is explicitly implemented.

Do not claim cluster-wide bandwidth enforcement.

Document future extension points for distributed coordination without implementing unnecessary Redis or distributed infrastructure.

## P4.10. MSI packaging and WIX7015

Investigate the existing `WIX7015` packaging failure.

Identify the actual root cause from the current build output.

Review:

- WiX project configuration.
- Toolchain versions.
- Required dependencies.
- Packaging inputs.
- Publish output paths.
- Service installation configuration.
- Installer architecture.
- Upgrade behavior.
- Referenced files and components.

Fix the root cause where possible.

Do not suppress the error without resolving the underlying issue.

Do not remove required installer functionality merely to produce a successful build.

Verify applicable packaging configurations.

Where environment support is available, verify:

- Clean installation.
- Service startup.
- Configuration initialization.
- Upgrade from an existing installation.
- Preservation of existing settings and stored data.
- Service restart.
- Uninstallation behavior.

If MSI verification remains blocked by an external dependency or unavailable environment, document:

- Exact error.
- Reproduction command.
- Root cause or remaining uncertainty.
- Attempted corrective actions.
- Required environment or dependency.
- Impact on release readiness.

Do not mark MSI packaging as verified unless the actual build succeeds.

Do not mark installation or upgrade as verified unless those operations were tested.

## P4.11. Documentation

Update the existing repository documentation.

Recommended documentation topics:

```text
docs/
  architecture/
    file-transfer-control.md
    streaming-upload-pipeline.md
    storage-staging-and-commit.md

  administration/
    file-transfer-settings.md
    file-transfer-monitoring.md

  api/
    file-transfer-errors.md
    file-transfer-settings-api.md

  deployment/
    bandwidth-and-proxy-configuration.md

  testing/
    file-transfer-verification.md
    file-transfer-performance-baseline.md
```

Adapt documentation placement to the repository's existing structure.

Document:

- Architecture and component responsibilities.
- Streaming upload and download flows.
- Concurrency semantics.
- Bandwidth accounting domain.
- Scheduler algorithm.
- Burst and reservation semantics.
- Runtime settings updates.
- Revision and recovery behavior.
- HTTP error contracts.
- SDK retry requirements.
- Configuration units and defaults.
- Monitoring and metric definitions.
- Reverse proxy requirements.
- Application-versus-wire bandwidth guarantees.
- Performance benchmark methodology.
- Deployment limitations.
- MSI verification status.

Update relevant README and repository instructions if required.

Remove obsolete documentation for the retired limiter architecture.

## P4 acceptance gate

P4 is GO only if:

- Runtime metrics are available and accurate.
- Web Admin displays real transfer statistics.
- Configuration mismatch is observable.
- Deterministic unit tests pass.
- Database-backed integration tests pass.
- Real-network bandwidth verification passes.
- Stress tests show stable resources.
- Supported deployment configurations are verified.
- Documentation reflects the implemented behavior.
- MSI packaging succeeds and required installation/upgrade checks are verified.

If MSI remains blocked, report P4 or release readiness as NO-GO, even if P1–P3 have independently passed.

---

# 3. Cross-Cutting Engineering Requirements

Apply these requirements throughout all phases.

## 3.1. Thread safety

- Use explicit synchronization for shared mutable state.
- Do not hold locks during asynchronous I/O.
- Prevent race conditions between admission, disposal, configuration updates, and shutdown.
- Avoid inconsistent configuration snapshots.
- Avoid unbounded background tasks.
- Use atomic operations where appropriate.

## 3.2. Security

Preserve all existing authorization and tenant isolation guarantees.

Enforce limits on untrusted request content.

Prevent:

- Unauthorized transfer admission.
- Path traversal.
- Cross-tenant temporary-file access.
- Multipart session ownership violations.
- Memory exhaustion from full-file buffering.
- Unbounded waiting queues.
- Temporary storage exhaustion caused by missing safeguards.
- Configuration-update bypasses.

Do not introduce new administrative endpoints without the appropriate authorization policies.

## 3.3. Error handling

Use typed errors for expected application conditions.

Do not catch and convert all exceptions into generic storage failures.

Preserve cancellation semantics.

Ensure cleanup operations do not hide the original exception.

Do not report success for incomplete operations.

## 3.4. Dependency injection and lifecycle

Ensure correct DI lifetimes.

Suggested lifetimes:

| Component | Lifetime |
|---|---|
| Central transfer limiter | Singleton |
| Bandwidth scheduler | Singleton-owned |
| Concurrency state | Singleton-owned |
| Runtime configuration manager | Singleton or justified equivalent |
| HTTP upload processing | Request-scoped |
| Storage service | Existing appropriate scope |
| Transfer lease | Per transfer |
| Rate-limited stream | Per transfer |

Do not capture scoped repositories or database contexts in singleton instances.

Ensure orderly scheduler shutdown and cancellation.

## 3.5. Code quality

Follow the existing repository's:

- Target frameworks.
- Nullable reference type conventions.
- Async programming conventions.
- Dependency injection patterns.
- Logging conventions.
- Testing architecture.
- Formatting and naming rules.

Avoid unnecessary external dependencies.

Prefer standard .NET capabilities where they satisfy the requirements.

Do not upgrade unrelated dependencies or target frameworks as part of this task unless required and justified.

Remove obsolete code after migration to the new architecture.

---

# 4. Implementation Sequence

Execute in the following order.

## Stage 0 — Baseline

- Repository audit.
- Reproduce defects.
- Record baseline tests and benchmarks.
- Identify all transfer entry points.

## Stage 1 — P1 Critical

- Central transfer control.
- Dynamic concurrency limiter.
- Dynamic bandwidth scheduler.
- Streaming standard upload.
- Streaming multipart upload.
- Download lifecycle.
- Cancellation and cleanup.
- Critical regression and real-network tests.

## Stage 2 — P2 High

- Typed settings model.
- Atomic persistence.
- Revision-aware runtime publication.
- Web Admin settings.
- HTTP 429 handling.
- SDK behavior.
- Migration and configuration tests.

## Stage 3 — P3 Optimization

- Unified file staging.
- Single-pass hashing.
- Buffer optimization.
- Multipart assembly.
- Content inspection optimization.
- Storage integrity and deduplication audit.
- Performance comparison.

## Stage 4 — P4 Operational

- Metrics and structured logging.
- Web Admin statistics.
- Health diagnostics.
- Complete integration and stress verification.
- Deployment verification.
- MSI correction and packaging verification.
- Documentation.
- Final acceptance report.

Use logically isolated commits for each implementation stage.

Do not mix unrelated changes.

Run targeted regression tests after each stage.

Run the full relevant regression suite before final acceptance.

If a stage fails, investigate and fix the failure before claiming that stage is complete.

---

# 5. Final Deliverables

Provide:

1. Refactored source code.
2. Updated automated tests.
3. Required database migrations.
4. Updated Web Admin.
5. Updated SDKs and API clients.
6. Architecture documentation.
7. Administrative configuration documentation.
8. API and error-contract documentation.
9. Monitoring and metrics documentation.
10. Before-and-after performance benchmarks.
11. Real-network bandwidth verification results.
12. Stress and resource-leak verification results.
13. Deployment verification results.
14. MSI build and installation verification results.
15. Commit identifiers for implementation stages.
16. Final GO/NO-GO report.

---

# 6. Required Final Report

Structure the final report as follows.

## Executive summary

Summarize the implemented architecture and remaining limitations.

## Defect resolution matrix

| Finding | Priority | Resolution | Tests | Status |
|---|---|---|---|---|
| Buffered upload before limiter | P1 | Actual implementation | Test references | GO/NO-GO |
| Runtime limiter reset | P1 | Actual implementation | Test references | GO/NO-GO |
| Settings precision loss | P2 | Actual implementation | Test references | GO/NO-GO |
| Partial settings persistence | P2 | Actual implementation | Test references | GO/NO-GO |
| Invalid HTTP 500 rejection | P2 | Actual implementation | Test references | GO/NO-GO |
| Redundant hashing reads | P3 | Actual implementation | Test references | GO/NO-GO |
| Multipart processing overhead | P3 | Actual implementation | Test references | GO/NO-GO |
| Operational visibility | P4 | Actual implementation | Test references | GO/NO-GO |
| WIX7015 packaging | P4 | Actual implementation | Build evidence | GO/NO-GO |

## Architecture changes

Describe:

- Added components.
- Modified components.
- Removed components.
- Dependency changes.
- Configuration changes.
- Public API changes.
- Database migrations.

## Bandwidth verification

Report actual measured values:

| Scenario | Configured rate | Measured aggregate rate | Burst allowance | Result |
|---|---:|---:|---:|---|
| Single upload | | | | |
| Concurrent uploads | | | | |
| Single download | | | | |
| Concurrent downloads | | | | |
| Multipart uploads | | | | |
| Live rate reduction | | | | |
| Live rate increase | | | | |

## Performance comparison

Report:

| Metric | Before | After | Difference |
|---|---:|---:|---:|
| Upload throughput | | | |
| Download throughput | | | |
| Managed allocations | | | |
| Peak memory | | | |
| Physical disk reads | | | |
| Physical disk writes | | | |
| Temporary storage consumption | | | |
| Hash calculation overhead | | | |
| Multipart assembly duration | | | |

Do not invent measurements.

Explicitly identify unavailable measurements and the reason they are unavailable.

## Build and test results

Include:

- Build commands.
- Test commands.
- Total tests executed.
- Passed tests.
- Failed tests.
- Skipped tests.
- Reasons for skipped tests.
- Supported deployment builds.
- MSI build result.

## Remaining limitations

Document all unresolved issues, environment blockers, compatibility changes, operational assumptions, and design decisions.

Distinguish verified behavior from expected or untested behavior.

## Final acceptance

Provide independent decisions:

```text
P1 — Critical Transfer Control: GO / NO-GO
P2 — Settings and API Correctness: GO / NO-GO
P3 — Storage Performance Optimization: GO / NO-GO
P4 — Operational Readiness: GO / NO-GO

Overall Production Release: GO / NO-GO
```

Overall production release is GO only when all mandatory acceptance gates have passed.

Do not mark a phase GO solely because code was implemented or unit tests passed.

The final decision must be supported by the required integration, network, persistence, performance, resource, and deployment evidence.

Do not conceal failed builds, skipped mandatory tests, unresolved defects, or unverified deployment behavior.

Implement the complete task.