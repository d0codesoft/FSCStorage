# Storage staging measurements

The standalone `scripts/StorageBenchmark` runs a256MiB generated file through the original production copy+hash implementation, six candidate buffer sizes, and the actual new production `StagedFile` factory. It snapshots assemblies into separate load contexts to avoid locking mutable build outputs. All implementations must produce identical SHA256/CRC32 and byte size. Three samples per case are preserved in [raw before](evidence/storage-buffers-before-20261202.json) and [raw matched after](evidence/storage-buffers-after-20261202.json); [summary CSV](evidence/storage-buffer-summary-20261202.csv) uses each metric's independent median.

| Case | Buffer | Median seconds | MiB/s | Median allocated bytes | Median CPU seconds | Logical read/write MiB |
|---|---:|---:|---:|---:|---:|---:|
| Original copy then production hash |1024KiB|0.905|282.9|2,313,360|1.328|512/256|
| Candidate pooled single pass |16KiB|1.453|176.2|336,920|2.938|256/256|
| Candidate pooled single pass |32KiB|1.186|215.9|285,272|2.234|256/256|
| Candidate pooled single pass |64KiB|1.128|226.9|255,920|1.953|256/256|
| Candidate pooled single pass |128KiB|0.939|272.6|343,128|1.375|256/256|
| Candidate pooled single pass |256KiB|0.887|288.6|198,912|1.281|256/256|
| Candidate pooled single pass |1024KiB|0.835|306.6|191,008|0.969|256/256|
| Actual production single-pass stage |256KiB|0.897|285.2|225,904|1.219|256/256|

The256KiB choice keeps one quarter of the per-active-stage buffer capacity of1MiB, while retaining throughput close to the original implementation. Network reservations remain independently bounded to16KiB reads/64KiB writes. Fragmented network reads are coalesced in the existing pooled disk buffer, so small TLS/body fragments do not force a physical write call for each fragment. The selected buffer is a measured local tradeoff, not a claim that it is optimal on every filesystem.

In this matched microbenchmark the production path retains similar warm-cache throughput, approximately90% fewer managed allocations, and half the algorithmic logical reads. It does not establish a large throughput gain. Both paths write one complete temporary256MiB file; pool retention increases the process's retained memory capacity. Median sampled live-managed/working-set observations were approximately5.5/44.7MB during the baseline case and10.9/53.9MB during the final production case in the same ordered process. Earlier candidate runs and retained pools affect those later peaks, so these are not isolated before/after memory comparisons. GC counts and all individual observations remain in the raw evidence.

The input uses a repeated random1MiB seed and a warm OS cache. No administrator cache flush, physical-device tracing or isolated-disk benchmark was performed. Logical read/write sizes come from the algorithm; actual physical disk traffic is explicitly unavailable. Allocation measurements include process instrumentation and async/reflection overhead. CPU and sampled memory include the5ms sampler. This benchmark measures staging, not HTTP, database commits, PDF handling, deduplication or assembly throughput.

The normal HTTP path additionally removes the former ASP.NET form-buffer file and local staging copy. Assembly changes from part reading plus two complete final-file hash rereads to one part-reading/verification/hash pass. These are source-verified logical I/O changes; the real HTTPS checkpoint separately measures complete transfers. Different TempPath/DataPath volumes can require a filesystem copy during publication and were not benchmarked here.

Reproduction after building the preP3server at commit`3df2916` into a separate directory:

```powershell
dotnet run --project scripts/StorageBenchmark/StorageBenchmark.csproj -c Release -- <preP3-server.dll> <result.json> <current-server.dll>
```

The original-method-only two-argument mode remains available. Do not point the baseline argument at a server after the private old hash method has been removed.
