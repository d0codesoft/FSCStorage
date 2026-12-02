# File transfer control

## Process scope and accounting

One DI-owned `FileTransferLimiter` maintains stable upload and download state for the lifetime of the server process. It is not a distributed or NIC traffic shaper. Upload and download have independent admission counters and shared byte budgets; every ordinary upload and every resumable part competes with other requests in its direction. An idle multipart session and local assembly hold no network slot.

Admission immediately rejects occupied capacity. Decreasing a limit below active transfers permits those transfers to finish and rejects new ones until the active count falls below the new limit. Increasing a limit makes its additional capacity available immediately. A lease releases once even when synchronous/asynchronous disposal races.

Each direction uses one monotonic `TimeProvider` timer and a FIFO queue, with at most 4096 waiting operations and 1024 outstanding reservations (at most 64 MiB). Supported concurrency is 1 through `Int32.MaxValue`; supported rates are 1 through `Int64.MaxValue` bytes/second. The bounded scheduler remains a separate resource limit, observable through typed capacity rejection.

The continuous token budget has `max(1, floor(rate/10))` bytes of burst credit. A grant is at most 64 KiB and can be smaller when the available budget or rate is small. Updating a rate first accounts elapsed time at the previous rate, then clamps existing credit to the new capacity. No-op updates preserve counters, waiters and credit; no replacement state or retired limiters accumulate.

Gross grants obey the integrated-rate envelope plus burst allowance. Reservations precede bounded I/O. Unused bytes on partial reads, EOF, cancellation or failure remain charged, so a delayed completion cannot manufacture a second burst. Actual body bytes and unused charged bytes are reported separately. Upload reads request at most 16 KiB to bound conservative partial-read overhead; known HTTP Content-Length caps the last request, and EOF is cached. Network quantum and disk buffer size are independent.

## Incoming HTTP content

The processing order is authentication and tenant/token authorization, header validation, admission, budgeted request-body reads, bounded MIME parsing/staging, complete form validation, and storage registration. MVC form value providers are disabled on all HTTP content-upload actions. No `IFormFile`, `Request.Form`, `ReadFormAsync` or `EnableBuffering` participates in this path.

Upload accounting includes multipart framing and metadata because the wrapper sits around `HttpRequest.Body`. Metadata can precede or follow the single `file` section. The parser validates the closing boundary and drains the bounded HTTP body before returning the staged artifact. It rejects duplicate/unknown metadata, extra files, invalid UTF-8, invalid boundaries and trailing epilogues. File size, total request bytes, sections, headers and metadata are independently bounded. Ordinary files retain the 128 MiB limit; larger files use the resumable API.

Route-based resumable uploads validate ownership/session/part identity before reading the body and revalidate when committing. Legacy form-based identity can follow the file; the authenticated tenant is established before admission, then parsed identity is checked before any part registration. Each HTTP request holds exactly one slot and budget. Internal server-only markers avoid counting the subsequent local staging copy again. Alternative service ingestion explicitly acquires its own slot and reserves before reads.

## Outgoing HTTP content

File authorization and availability checks precede admission. The HTTP result acquires a slot before response headers, holds it through completion/failure/cancellation, and copies via a response-body wrapper that reserves before each bounded write. It uses `FileStreamResult`, not a physical-file/sendfile path. Existing range behavior remains disabled. The application currently has no response compression middleware; adding representation transforms later requires keeping the accounting wrapper at the final body boundary.

Alternative service readers use pre-reserved `RateLimitedReadStream`; HTTP readers use an explicit unwrapped service path to avoid double accounting. Mid-response failures abort the connection instead of replacing an already committed status or ending an incomplete response as success.

Concurrency rejection returns HTTP 429 with `UploadConcurrencyLimitExceeded` or `DownloadConcurrencyLimitExceeded`. Bounded scheduler overload has a distinct capacity code. Ordinary bandwidth waiting does not itself return 429. No Retry-After is guessed when completion time is unknown. Size rejection is 413; cancellation and original Kestrel body errors retain their semantics.

## Interpretation of measurements

Application grants, consumed HTTP body, file payload, client completion and actual wire bytes are different quantities. TLS records, TCP retransmission, kernel/socket buffers and reverse-proxy buffering are outside these application counters. Outstanding grants can lag actual consumption by the bounded in-flight allowance; short windows must state this tolerance. See [proxy configuration](../deployment/bandwidth-and-proxy-configuration.md) and the executable verification harness under `scripts/TransferVerification` for deployment assumptions and observed evidence.

The P1 checkpoint independently exercised a real published Kestrel server over pinned HTTPS, including HTTP/2, aggregate upload/download limits, a headers-only occupied-slot probe receiving 429 before sending any body, a live identical-settings update, disconnection cleanup, chunked metadata ordering, malformed/oversized requests, and resumable integrity. See [checkpoint evidence](../testing/evidence/transfer-p1-checkpoint-20261202.json). This checkpoint is not final P4 production acceptance.
