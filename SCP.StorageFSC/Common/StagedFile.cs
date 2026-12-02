using System.Buffers;
using System.Security.Cryptography;
using System.Diagnostics;
using FscStorage.Security;

namespace scp.filestorage.Common;

/// <summary>Server-owned verified content, hashed during its only source read. Never supplied by a client.</summary>
internal sealed class StagedFile : IAsyncDisposable
{
    private const int BufferSize = 256 * 1024;
    private const int SampleSize = 4096;
    private int _ownsPath = 1;
    private readonly StorageTransferMetrics.TemporaryFileMeasurement _measurement;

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

    internal string TemporaryPath { get; }
    internal long Size { get; }
    internal string Sha256 { get; }
    internal string Crc32 { get; }
    internal ReadOnlyMemory<byte> Sample { get; }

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

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _ownsPath, 0) != 0) _measurement.Close(DeletePath(TemporaryPath));
        return ValueTask.CompletedTask;
    }

    private static bool DeletePath(string path)
    {
        try { var existed = File.Exists(path); File.Delete(path); return existed; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
