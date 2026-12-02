// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Buffers;
using System.Diagnostics;
using System.IO.Hashing;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

// Standalone process: no ProjectReference/build of the server and no production storage access.
// --baseline-assembly snapshots the old production hash method for repeatable before/after proof.
var baselineAssembly = args.Length > 0 ? Path.GetFullPath(args[0]) : null;
var outputPath = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.GetFullPath("storage-benchmark.json");
var productionAssembly = args.Length > 2 ? Path.GetFullPath(args[2]) : null;
var root = Path.Combine(Path.GetTempPath(), "fsc-storage-benchmark-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var inputPath = Path.Combine(root, "input.bin");
const long fileSize = 256L * 1024 * 1024;
var seed = new byte[1024 * 1024];
RandomNumberGenerator.Fill(seed);
await using (var create = new FileStream(inputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
    for (long written = 0; written < fileSize; written += seed.Length) await create.WriteAsync(seed);

MethodInfo? oldHash = null;
if (baselineAssembly is not null)
{
    oldHash = LoadServer(baselineAssembly, "baseline")
        .GetType("SCP.StorageFSC.Services.FileStorageService", throwOnError: true)!
        .GetMethod("CalculateFileHashesAsync", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("The baseline assembly must precede the single-pass storage change.");
}
var productionType = productionAssembly is null ? null : LoadServer(productionAssembly, "production").GetType("scp.filestorage.Common.StagedFile", throwOnError: true);
var productionStage = productionType?.GetMethod("CreateAsync", BindingFlags.NonPublic | BindingFlags.Static);
string? referenceSha = null, referenceCrc = null;

var results = new List<object>();
try
{
    if (oldHash is not null)
    {
        for (var iteration = 0; iteration < 3; iteration++)
            results.Add(await Measure("baseline-copy-then-production-hash", 1024 * 1024, iteration, async output =>
            {
                await using (var source = File.OpenRead(inputPath))
                await using (var destination = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true))
                    await source.CopyToAsync(destination, 1024 * 1024);
                return await (Task<(string Sha256, string Crc32, long FileSize)>)oldHash.Invoke(null, [output, CancellationToken.None])!;
            }, logicalReadBytes: fileSize * 2, logicalWrittenBytes: fileSize));
    }
    foreach (var bufferSize in new[] { 16 * 1024, 32 * 1024, 64 * 1024, 128 * 1024, 256 * 1024, 1024 * 1024 })
        for (var iteration = 0; iteration < 3; iteration++)
            results.Add(await Measure("candidate-single-pass-pooled-stage", bufferSize, iteration, output => CopyHashAsync(inputPath, output, bufferSize), fileSize, fileSize));
    if (productionStage is not null)
        for (var iteration = 0; iteration < 3; iteration++)
            results.Add(await Measure("production-single-pass-stage", 256 * 1024, iteration, async output =>
            {
                await using var source = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                var task = (Task)productionStage.Invoke(null, [source, root, fileSize, (long?)fileSize, CancellationToken.None])!;
                await task;
                var artifact = task.GetType().GetProperty("Result")!.GetValue(task)!;
                object Property(string name) => productionType!.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(artifact)!;
                try
                {
                    File.Move((string)Property("TemporaryPath"), output);
                    productionType!.GetMethod("DetachPath", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(artifact, null);
                    return ((string)Property("Sha256"), (string)Property("Crc32"), (long)Property("Size"));
                }
                finally { await ((IAsyncDisposable)artifact).DisposeAsync(); }
            }, fileSize, fileSize));

    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
    await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(new
    {
        timestampUtc = DateTime.UtcNow, runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
        os = System.Runtime.InteropServices.RuntimeInformation.OSDescription, fileSizeBytes = fileSize,
        iterations = 3, generatedInputPattern = "A random 1MiB seed repeated; no compression pipeline is exercised.",
        cachePolicy = "Warm OS cache; no administrator cache flush. Logical read/write sizes are algorithmic, not measured physical disk I/O.",
        physicalDiskReadBytes = (long?)null, physicalDiskWriteBytes = (long?)null,
        note = "Iteration0 includes cold JIT/pool effects; compare medians of all3 and retain individual samples. This microbenchmark does not measure HTTP or database commit.",
        samples = results
    }, new JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine($"Wrote {results.Count} samples to {outputPath}");
}
finally
{
    // All paths belong to this unique benchmark root. Loaded assembly snapshots remain until
    // process exit on Windows; preserve them for reproducibility instead of fighting file locks.
    File.Delete(inputPath);
    foreach (var output in Directory.EnumerateFiles(root, "*.stage")) File.Delete(output);
}

// Sample memory independently of the timed copy and compare each digest to the first run.
async Task<object> Measure(string operation, int bufferSize, int iteration,
    Func<string, Task<(string Sha256, string Crc32, long FileSize)>> run, long logicalReadBytes, long logicalWrittenBytes)
{
    var stagedPath = Path.Combine(root, Guid.NewGuid().ToString("N") + ".stage");
    using var process = Process.GetCurrentProcess();
    var allocated = GC.GetTotalAllocatedBytes(precise: true);
    var cpu = process.TotalProcessorTime;
    var collections = Enumerable.Range(0, 3).Select(GC.CollectionCount).ToArray();
    var managedPeak = GC.GetTotalMemory(false);
    long workingPeak = process.WorkingSet64;
    using var sampler = new Timer(_ =>
    {
        InterlockedMax(ref managedPeak, GC.GetTotalMemory(false));
        process.Refresh();
        InterlockedMax(ref workingPeak, process.WorkingSet64);
    }, null, TimeSpan.Zero, TimeSpan.FromMilliseconds(5));
    var watch = Stopwatch.StartNew();
    var hashes = await run(stagedPath);
    watch.Stop();
    sampler.Change(Timeout.Infinite, Timeout.Infinite);
    await sampler.DisposeAsync();
    if (hashes.FileSize != fileSize) throw new InvalidOperationException("Staged size mismatch.");
    referenceSha ??= hashes.Sha256;
    referenceCrc ??= hashes.Crc32;
    if (hashes.Sha256 != referenceSha || hashes.Crc32 != referenceCrc)
        throw new InvalidOperationException("The benchmark implementations produced different content fingerprints.");
    var result = new
    {
        operation, bufferSizeBytes = bufferSize, iteration, seconds = watch.Elapsed.TotalSeconds,
        throughputBytesPerSecond = fileSize / watch.Elapsed.TotalSeconds,
        cpuSeconds = (process.TotalProcessorTime - cpu).TotalSeconds,
        allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocated,
        collections = Enumerable.Range(0, 3).Select(g => GC.CollectionCount(g) - collections[g]).ToArray(),
        sampledPeakManagedBytes = managedPeak, sampledPeakWorkingSetBytes = workingPeak,
        logicalReadBytes, logicalWrittenBytes, peakStagedBytes = new FileInfo(stagedPath).Length,
        hashes.Sha256, hashes.Crc32
    };
    File.Delete(stagedPath);
    return result;
}

// Snapshot each candidate into its own load context so the current and baseline assemblies can coexist.
Assembly LoadServer(string assemblyPath, string label)
{
    var snapshotRoot = Path.Combine(root, label);
    Directory.CreateDirectory(snapshotRoot);
    var snapshot = Path.Combine(snapshotRoot, "scp.filestorage.dll");
    File.Copy(assemblyPath, snapshot);
    var context = new AssemblyLoadContext("StorageBenchmark." + label);
    context.Resolving += (loading, name) =>
    {
        if (name.Name == "System.IO.Hashing") return typeof(Crc32).Assembly;
        var dependency = Path.Combine(Path.GetDirectoryName(assemblyPath)!, name.Name + ".dll");
        if (!File.Exists(dependency)) return null;
        var copy = Path.Combine(snapshotRoot, name.Name + ".dll");
        if (!File.Exists(copy)) File.Copy(dependency, copy);
        return loading.LoadFromAssemblyPath(copy);
    };
    return context.LoadFromAssemblyPath(snapshot);
}

// Update both digests during the streaming copy to measure a single read/write pass.
static async Task<(string Sha256, string Crc32, long FileSize)> CopyHashAsync(string sourcePath, string destinationPath, int bufferSize)
{
    var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
    try
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var crc = new Crc32();
        await using var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var destination = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        long size = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(0, bufferSize))) != 0)
        {
            sha.AppendData(buffer, 0, read);
            crc.Append(buffer.AsSpan(0, read));
            await destination.WriteAsync(buffer.AsMemory(0, read));
            size += read;
        }
        return (Convert.ToHexString(sha.GetHashAndReset()), Convert.ToHexString(crc.GetCurrentHash()), size);
    }
    finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
}

// Use compare-and-exchange so overlapping timer callbacks cannot replace a newer peak with a smaller sample.
static void InterlockedMax(ref long target, long candidate)
{
    long previous;
    do { previous = Volatile.Read(ref target); if (candidate <= previous) return; }
    while (Interlocked.CompareExchange(ref target, candidate, previous) != previous);
}
