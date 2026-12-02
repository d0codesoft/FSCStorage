# File transfer baseline — 2 December 2026

The baseline was captured before production changes using the existing published Windows .NET 11 application, real Kestrel, pinned ephemeral TLS and HTTPS HTTP/1.1 on loopback. The harness creates private temporary configuration, database, storage, logs and ASP.NET form-buffer directories. It never uses an existing installation's data. Raw credentials and server logs remain in that private workspace; committed evidence contains no credentials.

Command (legacy baseline only):

```powershell
dotnet run --project scripts/TransferVerification/TransferVerification.csproj -c Release -- E:/project_net/FSCStorage/publish/win-x64/scp.filestorage.exe
```

Raw results: [transfer-baseline-20261202.json](evidence/transfer-baseline-20261202.json).

| Scenario | Configured bytes/s | Payload | Concurrency | Seconds | Client payload bytes/s |
|---|---:|---:|---:|---:|---:|
| Upload | 524,288 | 8 MiB | 1 | 15.208807 | 551,563 |
| Download | 524,288 | 8 MiB | 1 | 14.782057 | 567,486 |
| Upload | 5,242,880 | 32 MiB | 1 | 6.111967 | 5,489,956 |
| Aggregate downloads | 10,485,760 | 4 × 32 MiB | 4 | 11.900424 | 11,278,399 |
| Aggregate uploads | 5,242,880 | 4 × 8 MiB | 4 | 6.033920 | 5,560,967 |

Client throughput uses file payload bytes divided by full operation elapsed time. Old token buckets start with one second of tokens and replenish on one-second boundaries; whole-operation rates above the configured rate are consistent with this burst, and are not steady-state throughput measurements.

## Reproduced defects

With one upload slot occupied, a second 8 MiB upload completed its HttpContent serialization into the transport in 0.064723 s and returned **HTTP 500** after 0.092361 s. Source inspection confirms automatic `IFormFile` buffering happens before service admission. Serialization completion alone cannot prove exactly when Kestrel consumed every byte, because TLS and socket buffering also exist.

Reapplying the unchanged 512 KiB/s setting while an upload held the only configured slot allowed a second upload. Both returned HTTP 200 and overlapped, taking 26.140734 s and 27.028975 s respectively. This verifies concurrency-state reset through the public settings API.

The low-rate 8 MiB upload serialized in 0.070958 s but finished in 15.208807 s. The 32 MiB upload serialized in 0.265979 s and finished in 6.111967 s. These observations corroborate the buffering problem without treating client serialization as an exact server consumption counter.

## Resource observations and limitations

Twenty-millisecond sampling observed maximum server working set **141,553,664 bytes**, private process memory **64,688,128 bytes**, combined configured-TempPath/ASP.NET temporary-file size **33,554,432 bytes**, and **4** simultaneous temporary files. Sampling can miss shorter peaks. The legacy storage service additionally creates `.tmp_*` files under DataPath; those files were not sampled. Consequently the recorded temporary-file peak is an observed subset and does not establish the maximum total staging footprint. These process memory figures are not managed allocation totals or managed heap size.

Host: Windows 10.0.26100, .NET 11.0.0, 8 logical CPUs. Both endpoints ran on one host, so the results do not establish WAN or physical network performance. Payload generation repeats a random 64 KiB block and does not represent all compression workloads. Concurrent CPU, antivirus and filesystem cache effects were not isolated.

The published baseline exposes no independent scheduler-granted or application HTTP-body-byte counters. Physical wire throughput, physical disk I/O, managed allocations, GC heap size, hash-only duration and local multipart assembly timing were unavailable in this run. They must not be inferred from client elapsed time, working set or process I/O counters. Logical read/write amplification is a source-audit estimate only and is workload dependent. No physical-disk improvement claim is supported by these measurements.

The standalone baseline harness intentionally calls the legacy per-setting API to reproduce its defect. It must be adapted to the atomic settings contract for verification after the refactor.
