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

P1 maximum sampled working set was 148,721,664 bytes, private memory 68,354,048 bytes, application staging 33,554,432 bytes, and ASP.NET form-buffer temporary storage **zero**. Baseline maxima were 141,553,664 bytes working set, 64,688,128 bytes private memory, and 33,554,432 bytes combined temporary storage. Those single-run process peaks do not establish a managed-memory improvement or a change in physical I/O amplification.

This checkpoint predates the administrative statistics endpoint. Its scheduler-granted and application HTTP-body counters are explicitly null in the evidence. Later verification must measure those accounting domains independently.

## Verification boundaries

The recorded checkpoint establishes direct Windows Kestrel behavior over pinned HTTPS HTTP/1.1 and HTTP/2. Reverse-proxy deployment, Linux execution, Windows Service installation, MSI clean install/upgrade/uninstall, interrupted persistence publication, and final settings recovery are separate acceptance requirements. They must be reported as unverified until exercised. Counter-based deterministic scheduler tests complement the empirical network tests; client throughput alone cannot prove a strict scheduler byte-budget invariant.

All test credentials, certificates, configuration and raw logs remain in the private temporary workspace printed by the harness. Only sanitized result JSON/CSV is committed. Keep raw private artifacts out of issue attachments and release bundles.
