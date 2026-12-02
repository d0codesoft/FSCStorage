# File transfer verification evidence

The real-network harness is a standalone .NET 11 console project. It starts the actual published application with private, isolated configuration/storage and a pinned ephemeral HTTPS certificate. It uses HTTP clients for transfers and raw TLS requests for admission probes. It does not use TestServer.

The legacy baseline captured the original defects before production changes. See [baseline methodology](file-transfer-performance-baseline.md) and [raw baseline evidence](evidence/transfer-baseline-20261202.json).

## P1 checkpoint

```powershell
dotnet run --project scripts/TransferVerification/TransferVerification.csproj -c Release -- E:/project_net/FSCStorage/publish/win-x64/scp.filestorage.exe --p1
```

This mode deliberately uses the legacy generic settings API to validate the P1 checkpoint before atomic settings are introduced. It is not compatible with the final generic-settings bypass protection. Results: [11 passing real-network scenarios](evidence/transfer-p1-checkpoint-20261202.json), [throughput comparison CSV](evidence/transfer-throughput-comparison-20261202.csv).

The critical admission test sends a first request's headers and 64 KiB of an incomplete file body, keeping its slot occupied. It then sends only the second request's headers, declaring an 8 MiB body, and transmits **zero body bytes**. Receiving HTTP 429 proves that the server can reject at admission without needing the complete body. Reapplying unchanged bandwidth settings leaves that first lease occupied and the next header-only request still returns 429. Closing the stalled connection releases its slot, demonstrated by a subsequent successful upload.

The checkpoint also verifies metadata before and after file content; chunked HTTP/1.1 without Content-Length; HTTPS HTTP/2 upload/download; malformed request HTTP 400 with no registered record; declared oversized request HTTP 413 without sending a body; two concurrent resumable parts sharing the upload budget; background merge completion; and exact SHA-256/length integrity. Downloads consume the response as a stream.

| Scenario | Configured bytes/s | Before client payload bytes/s | P1 client payload bytes/s |
|---|---:|---:|---:|
| 8 MiB upload | 524,288 | 551,563 | 481,885 |
| 8 MiB download | 524,288 | 567,486 | 525,791 |
| 32 MiB upload | 5,242,880 | 5,489,956 | 4,950,359 |
| Four 8 MiB uploads | 5,242,880 | 5,560,967 | 5,169,737 |
| Four 32 MiB downloads | 10,485,760 | 11,278,399 | 10,459,336 |

These are whole-operation measurements with one run per scenario, not statistical performance claims. The old implementation grants a one-second initial burst; the new implementation intentionally bounds that burst more tightly. A lower whole-operation rate is therefore not, by itself, evidence of a storage regression. The P1 checkpoint additionally performs integrity hashing in the client, so processing overhead is included. Do not infer physical disk throughput or managed allocations from these values.

P1 maximum sampled working set was 148,721,664 bytes, private memory 68,354,048 bytes, configured-TempPath staging 33,554,432 bytes, and ASP.NET form-buffer temporary storage **zero**. Baseline maxima were 141,553,664 bytes working set, 64,688,128 bytes private memory, and 33,554,432 bytes combined configured-TempPath/ASP.NET temporary storage. Both historical samples omit legacy/P1 `.tmp_*` files under DataPath, so they are observed subsets, not total staging footprints. Those single-run process peaks do not establish a managed-memory improvement or a change in physical I/O amplification.

This checkpoint predates the administrative statistics endpoint. Its scheduler-granted and application HTTP-body counters are explicitly null in the evidence. Later verification must measure those accounting domains independently.

## P2 checkpoint

```powershell
dotnet run --project scripts/TransferVerification/TransferVerification.csproj -c Release -- E:/project_net/FSCStorage/publish/win-x64/scp.filestorage.exe --p2
```

[Eight passing real HTTPS/SQLite scenarios](evidence/transfer-p2-checkpoint-20261202.json) verify all twelve fields of the atomic settings snapshot, equal persisted/applied revisions, runtime multipart capabilities, coupled validation rollback without partial writes, stale-revision HTTP 409, HTTP 400 for every managed key through the generic endpoint, and exact 512 KiB/s, 1 MiB/s + 1 byte/s and `long.MaxValue` rate round-trips. Concurrent updates sharing one expected revision produce exactly one success and one conflict. The actual application process is terminated and restarted against the same private configuration/database; all twelve settings and their persisted/applied revision survive. The initial settings are restored afterward.

This checkpoint does not depend on P4 metrics. It verifies observable validation atomicity and compare-and-swap behavior through real application/database components. Deliberately injected failures inside a SQLite transaction or between persistence and publication are additional repository integration tests, not established by the successful public-API cases alone.

The SDK focused suite also covers typed 429 errors, optional Retry-After, bounded GET retry, cancellation, ordinary POST non-replay, streaming download ownership, advertised multipart capability deserialization, and part selection under changed bounds, limited part counts and extreme integer values.

## P3 checkpoint

```powershell
dotnet run --project scripts/TransferVerification/TransferVerification.csproj -c Release -- E:/project_net/FSCStorage/publish/win-x64/scp.filestorage.exe --p3
```

[Thirteen passing real HTTPS scenarios](evidence/transfer-p3-checkpoint-20261202.json) repeat the P1 transfer matrix using atomic settings and add concurrent first-seen duplicate uploads, reference isolation after deleting one duplicate, external-key replacement and same-content replacement. Completed multipart sessions expose a stable public file GUID and their merged content downloads with the expected length and SHA-256.

| Scenario | Configured bytes/s | P1 client payload bytes/s | P3 client payload bytes/s |
|---|---:|---:|---:|
| 8 MiB upload | 524,288 | 481,885 | 485,436 |
| 8 MiB download | 524,288 | 525,791 | 525,975 |
| 32 MiB upload | 5,242,880 | 4,950,359 | 5,167,502 |
| Four 8 MiB uploads | 5,242,880 | 5,169,737 | 5,270,051 |
| Four 32 MiB downloads | 10,485,760 | 10,459,336 | 10,444,269 |

For the low-rate 8 MiB upload, client transport serialization finished after 15.423814 seconds, compared with 0.070958 seconds in the original buffered baseline. This supports effective backpressure but is not a direct server-consumption or physical-wire counter. The header-only rejection probe independently proves admission without receiving the rejected request body.

P3 maximum sampled working set was 150,028,288 bytes, private memory 71,069,696 bytes and handle count 788. Sampling observed zero ASP.NET form-buffer bytes and zero legacy DataPath `.tmp_*` bytes. Maximum sampled TempPath/combined tracked staging was 33,292,288 bytes. A twenty-millisecond sample may miss a briefly complete staging file just before it is moved. Historical baseline/P1 temporary-file sampling omitted DataPath `.tmp_*` files, so total temporary footprint has no complete measured baseline.

This run omitted the optional profiler to retain the earlier process-memory measurement conditions. Its two extra storage-commit scenarios and ordinary host activity still prevent a statistically controlled memory/performance claim. Scheduler/body counters were not queried at this checkpoint. Separate storage microbenchmarks, deterministic tests and the later operational network run cover additional accounting and allocation domains.

## Final UI-inclusive operational network run

```powershell
dotnet run --project scripts/TransferVerification/TransferVerification.csproj -c Release -- E:/project_net/FSCStorage/publish/win-x64/scp.filestorage.exe --verify --counters H:/Temp/admin/fsc-diagnostics/dotnet-counters.exe
```

The [final UI-inclusive run passed all 28 scenarios](evidence/transfer-operational-20261202.json). Its [pre-launch binary manifest](evidence/transfer-operational-binary-20261202.json) records server DLL SHA-256 `E60E2955A7FA4EE9C875949D3958C6FE32DA97199B21E6214F3B895C0BF9A8E1`. The [bandwidth CSV](evidence/transfer-operational-bandwidth-20261202.csv) separates payload, HTTP body, prepaid grants, client duration and the statistics observation window. Every selected static grant window obeyed its configured-rate integral plus declared burst and starting outstanding allowance; no percentage tolerance was applied. Deterministic tests separately prove the scheduler invariant for constant and changing rates.

| Scenario | Limit bytes/s | Client payload bytes/s | HTTP body bytes | Granted bytes |
|---|---:|---:|---:|---:|
| 8 MiB upload | 524,288 | 485,922 | 8,388,934 | 9,035,476 |
| 8 MiB download | 524,288 | 525,877 | 8,388,608 | 8,388,608 |
| 32 MiB upload | 5,242,880 | 5,204,530 | 33,554,758 | 33,816,538 |
| Four 8 MiB uploads | 5,242,880 | 5,224,267 | 33,555,736 | 33,716,878 |
| Four 32 MiB downloads | 10,485,760 | 10,484,385 | 134,217,728 | 134,217,728 |
| Four 5 MiB resumable parts | 5,242,880 | 5,318,973 | 20,972,220 | 21,071,749 |
| 128 MiB standard upload | 52,428,800 | 47,596,058 | 134,218,054 | 136,003,108 |
| 256 MiB multipart upload | 52,428,800 | 52,724,070 | 268,436,204 | 270,984,091 |
| 1 GiB multipart upload | 52,428,800 | 52,071,422 | 1,073,744,912 | 1,084,903,547 |
| 1 GiB streamed download | 104,857,600 | 78,401,685 | 1,073,741,824 | 1,073,741,824 |

The 1 GiB fixture used sixteen 64 MiB parts with four requests at a time, then validated the merged public file ID, SHA-256 and streamed download. The upload took 20.620559 seconds; download plus client integrity checks took 13.695392 seconds. Limits are ceilings; the result does not assert that storage, TLS and client hashing can attain the 100 MiB/s download maximum.

The run verified a live reduction to 512 KiB/s (1,156,909 granted bytes over 2.213084 seconds) and an increase to 5 MiB/s (6,392,617 granted bytes over 1.225613 seconds). The latter exceeds the old rate's permitted envelope while respecting the new one. Raw header-only rejections, stalled clients, both actual SDKs, non-admin tenant/token boundaries, one-pass legacy MIME accounting, malformed/storage-failure cleanup, 20 upload clients, 50 download clients and crash/restart recovery also passed. Public liveness/readiness remained successful with capacity occupied; 60/300/900-second monitoring histories were populated, UTC and bounded, and unauthorized monitoring was denied.

During 1,000 live updates over 21.762758 seconds, [21 runtime observations](evidence/transfer-runtime-summary-20261202.json) showed exactly **9 active timers** before, throughout and after the update window. Server handles were 808 before, 806 while the stalled request remained open, and 802 after disconnection. Private memory was 54,489,088 bytes before and 56,344,576 after updates; this retained-memory difference is not a cumulative allocation total. Last-GC committed memory ranged from 17,936,384 to 23,793,664 bytes during the window. The allocation metric is a bytes-per-second series, not cumulative bytes; see its exact exported units and [collector session](evidence/transfer-runtime-counter-session-20261202.json).

Overall sampled peaks were working set 176,566,272 bytes, private memory 80,728,064 bytes and handle count 895. Tracked temporary space peaked at 2,145,910,784 bytes while 1 GiB of persisted parts overlapped the assembly stage. ASP.NET body buffering and legacy DataPath `.tmp_*` files remained zero. Final upload/download active counts, waiting operations and outstanding grants were zero, and application temporary files were empty. The pre-crash and new-process statistics are kept separately because restart intentionally resets process counters. These larger workloads and optional profiler are not a controlled process-memory comparison with the original small-file baseline.

The earlier successful 28-scenario/7-proxy run is preserved under [pre-UI-fix evidence](evidence/pre-ui-fix-20261202/transfer-operational-20261202.json); its binary manifest records the earlier server DLL. The initial 27-scenario operational run remains under [initial evidence](evidence/operational-initial-20261202/results.json). Only the top-level operational/proxy artifacts describe the final UI-inclusive bundle.

## Verified portable reverse proxy

```powershell
dotnet run --project scripts/TransferVerification/TransferVerification.csproj -c Release -- E:/project_net/FSCStorage/publish/win-x64/scp.filestorage.exe --proxy-quick --nginx H:/Temp/admin/fsc-nginx-portable/nginx-1.31.10/nginx.exe
```

[Seven proxy scenarios passed](evidence/transfer-proxy-20261202.json) using the [official portable Nginx build](evidence/nginx-distribution-20261202.json), pinned frontend HTTPS HTTP/1.1 and HTTP/2, and HTTPS upstream with fixture-certificate verification and SNI. The fixture trusts forwarded headers only from loopback, overwrites forwarding headers, disables request/response buffering and leaves size enforcement to the application.

The final UI-inclusive proxy bundle records the same server DLL identity as the final direct run in its [binary manifest](evidence/transfer-proxy-binary-20261202.json). The low-rate 8 MiB upload took 17.162321 seconds and finished transport serialization after 13.175095 seconds. Its 8,929,959 prepaid bytes remained below the 9,084,793-byte observation ceiling. Four upload and download clients shared their directional budgets. An occupied-slot request received 429 after sending only its headers and zero body bytes. No proxy client-body or response temporary bytes were observed at 20 ms sampling. These prove the selected proxy/application profile; they do not establish strict physical-wire shaping or Linux Nginx/IIS/ARR deployment behavior. Windows Nginx is documented as a beta implementation with one effective worker.

## Verification boundaries

Recorded network evidence covers direct Windows Kestrel and the selected Windows portable Nginx HTTPS-to-HTTPS profile. Linux Nginx, IIS/ARR, Linux execution, Windows Service installation and MSI clean install/upgrade/uninstall remain separate deployment gates. Actual process/settings/staging restart recovery passed; injected transaction/publication failures are documented separately in the acceptance matrix. Deterministic scheduler tests complement empirical network observations; client throughput alone cannot prove a strict byte-budget invariant.

All test credentials, certificates, configuration and raw logs remain in the private temporary workspace printed by the harness. Only sanitized result JSON/CSV is committed. Keep raw private artifacts out of issue attachments and release bundles.

## Optional runtime counter collection

The harness accepts `--counters <dotnet-counters-executable>` to attach an external diagnostic collector. For this session, `dotnet-counters` 10.0.750501 was installed into a private temporary tools directory; it is not a production or solution dependency. The collector records one-second `System.Runtime` observations in `runtime-counters.json`, and records exit/completeness information separately. Exported timestamps are normalized to UTC. It observes only the initial server process; an intentional crash/restart ends that collection.

Example after installing the diagnostic tool into a chosen tools directory:

```powershell
dotnet run --project scripts/TransferVerification/TransferVerification.csproj -c Release -- E:/project_net/FSCStorage/publish/win-x64/scp.filestorage.exe --verify --counters H:/Temp/admin/fsc-diagnostics/dotnet-counters.exe
```

Interpret managed allocation counters separately from live heap, committed GC memory, process private memory and working set. The allocation metric is approximate and excludes native allocations. One-second observations can miss short peaks, and collector startup leaves an initial observation gap. Historical baseline/P1 runs did not have this collector, so new managed counter results cannot establish a before/after allocation improvement. See the [official diagnostic tool reference](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-counters) and [runtime metric definitions](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/built-in-metrics-runtime).
