// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Buffers;
using System.Security.Cryptography;
using System.Diagnostics;
using FscStorage.Security;

namespace scp.filestorage.Common;

/// <summary>Server-owned verified content, hashed during its only source read. Never supplied by a client.</summary>
internal sealed class StagedFile : IAsyncDisposable
{
    /// <summary>
    /// Size in bytes of the pooled buffer used to coalesce staging writes.
    /// </summary>
    private const int BufferSize = 256 * 1024;
    /// <summary>
    /// Maximum number of initial content bytes retained for format detection.
    /// </summary>
    private const int SampleSize = 4096;
    /// <summary>
    /// Atomic flag guarding whether disposal can delete the stage and complete its measurement.
    /// </summary>
    private int _ownsPath = 1;
    /// <summary>
    /// Measurement of the temporary file lifetime and written bytes.
    /// </summary>
    private readonly StorageTransferMetrics.TemporaryFileMeasurement _measurement;

    /// <summary>
    /// Initializes a new instance for a fully verified stage and takes ownership of its temporary path and measurement.
    /// </summary>
    /// <param name="temporaryPath">Private path containing the complete verified bytes.</param>
    /// <param name="size">Verified byte count.</param>
    /// <param name="sha256">Uppercase hexadecimal SHA-256 digest of the bytes.</param>
    /// <param name="crc32">Uppercase hexadecimal CRC-32 checksum of the bytes.</param>
    /// <param name="sample">Leading bytes retained for content detection.</param>
    /// <param name="measurement">Active temporary file measurement to complete at release.</param>
    private StagedFile(string temporaryPath, long size, string sha256, string crc32, ReadOnlyMemory<byte> sample,
        StorageTransferMetrics.TemporaryFileMeasurement measurement)
    {
        TemporaryPath = temporaryPath;
        Size = size;
        Sha256 = sha256;
        Crc32 = crc32;
        Sample = sample;
        _measurement = measurement;
    }

    /// <summary>
    /// Gets the private filesystem path of the verified artifact.
    /// </summary>
    internal string TemporaryPath { get; }
    /// <summary>
    /// Gets the validated size of the staged payload in bytes.
    /// </summary>
    internal long Size { get; }
    /// <summary>
    /// Gets the uppercase hexadecimal SHA-256 digest computed while staging.
    /// </summary>
    internal string Sha256 { get; }
    /// <summary>
    /// Gets the uppercase hexadecimal CRC-32 checksum computed while staging.
    /// </summary>
    internal string Crc32 { get; }
    /// <summary>
    /// Gets the initial bytes retained for format and compression detection.
    /// </summary>
    internal ReadOnlyMemory<byte> Sample { get; }

    /// <summary>
    /// Streams the input once to private staging while checking its length, hashing the bytes, and sampling the prefix.
    /// </summary>
    /// <param name="source">Readable source stream. Ownership remains with the caller.</param>
    /// <param name="temporaryRoot">Directory under which to create the private artifact.</param>
    /// <param name="maximumBytes">Positive upper limit on bytes accepted from the stream.</param>
    /// <param name="expectedBytes">Exact expected input size, or null when only the upper limit applies.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A verified artifact that owns its temporary path until detached or disposed.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The maximum is nonpositive or the expected size falls outside the allowed range.</exception>
    /// <exception cref="InvalidDataException">The input exceeds its bound or differs from its declared length.</exception>
    internal static async Task<StagedFile> CreateAsync(Stream source, string temporaryRoot, long maximumBytes,
        long? expectedBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryRoot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        if (expectedBytes < 0 || expectedBytes > maximumBytes) throw new ArgumentOutOfRangeException(nameof(expectedBytes));
        cancellationToken.ThrowIfCancellationRequested();
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(temporaryRoot);
        else Directory.CreateDirectory(temporaryRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = FileStoragePathBuilder.ResolveUnderRoot(temporaryRoot, $"{Guid.CreateVersion7():N}.stage");
        var sample = new byte[SampleSize];
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        var sampleLength = 0;
        var successful = false;
        var started = Stopwatch.GetTimestamp();
        long writtenBytes = 0, hashedBytes = 0, hashingTicks = 0;
        var metricResult = StorageMetricResult.Failed;
        StorageTransferMetrics.TemporaryFileMeasurement? measurement = null;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                BufferSize = 1, Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            long size = 0;
            var buffered = 0;
            var effectiveMaximum = expectedBytes ?? maximumBytes;
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var crc32 = new System.IO.Hashing.Crc32();
            await using (var output = new FileStream(path, options))
            {
                measurement = StorageTransferMetrics.TemporaryCreated();
                if (OperatingSystem.IsWindows()) SecretFilePermissions.ProtectFile(path);
                while (true)
                {
                    // Probe at most one byte beyond the bound, even for a lying or nonseekable input.
                    var remaining = effectiveMaximum - size;
                    var available = BufferSize - buffered;
                    var requested = remaining >= available ? available : (int)remaining + 1;
                    var read = await source.ReadAsync(buffer.AsMemory(buffered, requested), cancellationToken);
                    if (read == 0) break;
                    if (read > remaining) throw new InvalidDataException("The staged content exceeds its maximum size.");
                    cancellationToken.ThrowIfCancellationRequested();
                    var hashingStarted = Stopwatch.GetTimestamp();
                    sha256.AppendData(buffer, buffered, read);
                    crc32.Append(buffer.AsSpan(buffered, read));
                    hashingTicks += Stopwatch.GetTimestamp() - hashingStarted;
                    hashedBytes += read;
                    var sampled = Math.Min(read, SampleSize - sampleLength);
                    buffer.AsSpan(buffered, sampled).CopyTo(sample.AsSpan(sampleLength));
                    sampleLength += sampled;
                    size += read;
                    buffered += read;
                    if (buffered == BufferSize)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, buffered), cancellationToken);
                        writtenBytes += buffered;
                        measurement.Written(buffered);
                        buffered = 0;
                    }
                }
                if (expectedBytes.HasValue && size != expectedBytes.Value)
                    throw new InvalidDataException("The staged content length does not match its declared length.");
                if (buffered > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, buffered), cancellationToken);
                    writtenBytes += buffered;
                    measurement.Written(buffered);
                }
                await output.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var finalHashStarted = Stopwatch.GetTimestamp();
            var sha256Hex = Convert.ToHexString(sha256.GetHashAndReset());
            var crc32Hex = Convert.ToHexString(crc32.GetCurrentHash());
            hashingTicks += Stopwatch.GetTimestamp() - finalHashStarted;
            var artifact = new StagedFile(path, size, sha256Hex, crc32Hex, sample.AsMemory(0, sampleLength), measurement!);
            successful = true;
            metricResult = StorageMetricResult.Completed;
            return artifact;
        }
        catch (OperationCanceledException) { metricResult = StorageMetricResult.Cancelled; throw; }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            if (!successful)
            {
                var deleted = DeletePath(path);
                measurement?.Close(deleted);
            }
            StorageTransferMetrics.RecordStage(writtenBytes, hashedBytes, Stopwatch.GetTimestamp() - started, hashingTicks, metricResult);
        }
    }

    /// <summary>Call only after a successful move/publication, when the caller takes path ownership.</summary>
    internal void DetachPath()
    {
        if (Interlocked.Exchange(ref _ownsPath, 0) != 0) _measurement.Close(deleted: false);
    }

    /// <summary>
    /// Releases an owned temporary path and closes the staging measurement once.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _ownsPath, 0) != 0) _measurement.Close(DeletePath(TemporaryPath));
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Attempts to remove an owned stage and reports whether it existed before deletion.
    /// </summary>
    /// <param name="path">Temporary path to delete.</param>
    /// <returns>True if an existing file was removed. Otherwise, false.</returns>
    private static bool DeletePath(string path)
    {
        try { var existed = File.Exists(path); File.Delete(path); return existed; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
