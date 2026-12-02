// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Defines the xUnit collection that serializes tests listening to storage metrics.
/// </summary>
[CollectionDefinition("Storage metrics", DisableParallelization = true)]
public sealed class StorageMetricsCollection { }

/// <summary>
/// Exercises staging telemetry, temporary ownership, and bounded duration reporting.
/// </summary>
[Collection("Storage metrics")]
public sealed class StorageTransferMetricsTests : IDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-storage-metrics", Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Verifies that staging reports bytes read and tracks temporary ownership until it is released.
    /// </summary>
    [Fact]
    public async Task Staging_ReportsActualBytesAndOwnedLifetime()
    {
        var before = StorageTransferMetrics.GetSnapshot();
        var staged = await StagedFile.CreateAsync(new MemoryStream("hello"u8.ToArray()), _root, 100, 5, TestContext.Current.CancellationToken);
        var active = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.StagedBytes + 5, active.StagedBytes);
        Assert.Equal(before.HashedBytes + 5, active.HashedBytes);
        Assert.Equal(before.ActiveTemporaryFiles + 1, active.ActiveTemporaryFiles);
        Assert.Equal(before.ActiveTemporaryBytes + 5, active.ActiveTemporaryBytes);
        await staged.DisposeAsync();
        var after = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.ActiveTemporaryFiles, after.ActiveTemporaryFiles);
        Assert.Equal(before.ActiveTemporaryBytes, after.ActiveTemporaryBytes);
        Assert.Equal(before.TotalTemporaryFilesCreated + 1, after.TotalTemporaryFilesCreated);
        Assert.Equal(before.TotalTemporaryFilesDeleted + 1, after.TotalTemporaryFilesDeleted);
        Assert.True(after.StagingSeconds > before.StagingSeconds);
        Assert.True(after.HashingSeconds > before.HashingSeconds);
    }

    /// <summary>
    /// Verifies that detachment followed by racing disposal updates ownership metrics once.
    /// </summary>
    [Fact]
    public async Task DetachingAndConcurrentDisposal_ReleaseOwnershipExactlyOnce()
    {
        var before = StorageTransferMetrics.GetSnapshot();
        var staged = await StagedFile.CreateAsync(new MemoryStream("hello"u8.ToArray()), _root, 100, 5, TestContext.Current.CancellationToken);
        var destination = Path.Combine(_root, "published.bin");
        File.Move(staged.TemporaryPath, destination);
        staged.DetachPath();
        staged.DetachPath();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () => await staged.DisposeAsync())));
        var after = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.ActiveTemporaryFiles, after.ActiveTemporaryFiles);
        Assert.Equal(before.ActiveTemporaryBytes, after.ActiveTemporaryBytes);
        Assert.Equal(before.TotalTemporaryFilesDeleted, after.TotalTemporaryFilesDeleted);
        Assert.True(File.Exists(destination));
    }

    /// <summary>
    /// Verifies that unsuccessful staging clears the ownership gauges and counts the file that was removed.
    /// </summary>
    /// <param name="cancelled">Whether staging ends with cancellation instead of a read error.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOrCancelledStaging_ReleasesGaugesAndCountsActualUnlink(bool cancelled)
    {
        var before = StorageTransferMetrics.GetSnapshot();
        using var source = new FailingSource(cancelled);
        if (cancelled)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StagedFile.CreateAsync(source, _root, 100, null, TestContext.Current.CancellationToken));
        else
            await Assert.ThrowsAsync<IOException>(() => StagedFile.CreateAsync(source, _root, 100, null, TestContext.Current.CancellationToken));
        var after = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.ActiveTemporaryFiles, after.ActiveTemporaryFiles);
        Assert.Equal(before.ActiveTemporaryBytes, after.ActiveTemporaryBytes);
        Assert.Equal(before.TotalTemporaryFilesCreated + 1, after.TotalTemporaryFilesCreated);
        Assert.Equal(before.TotalTemporaryFilesDeleted + 1, after.TotalTemporaryFilesDeleted);
        Assert.Empty(Directory.EnumerateFiles(_root));
    }

    /// <summary>
    /// Verifies that duration and gauge metric tags have bounded cardinality.
    /// </summary>
    [Fact]
    public async Task Meter_DurationsAndGaugesHaveOnlyBoundedAttributes()
    {
        StorageTransferMetrics.GetSnapshot();
        var measurements = new ConcurrentBag<(string Name, double Value, KeyValuePair<string, object?>[] Tags)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, owner) => { if (instrument.Meter.Name == "FSCStorage.Storage") owner.EnableMeasurementEvents(instrument); }
        };
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => measurements.Add((instrument.Name, value, tags.ToArray())));
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => measurements.Add((instrument.Name, value, tags.ToArray())));
        listener.Start();
        await using (var staged = await StagedFile.CreateAsync(new MemoryStream("hello"u8.ToArray()), _root, 100, 5, TestContext.Current.CancellationToken)) { }
        Assert.Empty(measurements); // Operation paths enqueue; listener callbacks run only during external collection.
        StorageTransferMetrics.FlushMeasurements();
        listener.RecordObservableInstruments();
        Assert.Contains(measurements, item => item.Name == "fsc.storage.staging.duration" && item.Value > 0);
        Assert.Contains(measurements, item => item.Name == "fsc.storage.hashing.duration" && item.Value > 0);
        Assert.Contains(measurements, item => item.Name == "fsc.storage.temporary.bytes" && item.Value >= 0);
        foreach (var measurement in measurements)
            foreach (var tag in measurement.Tags)
            {
                Assert.Contains(tag.Key, new[] { "operation", "result", "reason", "direction" });
                Assert.Contains(tag.Value?.ToString(), new[] { "staging", "hashing", "merge", "commit", "completed", "failed", "cancelled" });
            }
    }

    /// <summary>
    /// Verifies that duration samples cannot exceed the queue bound and that overflow is surfaced in telemetry.
    /// </summary>
    [Fact]
    public void DurationQueue_OverflowIsBoundedAndObservable()
    {
        StorageTransferMetrics.FlushMeasurements();
        long dropped = 0;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, owner) =>
            { if (instrument.Meter.Name == "FSCStorage.Storage" && instrument.Name == "fsc.storage.duration.dropped") owner.EnableMeasurementEvents(instrument); }
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => dropped = value);
        listener.Start();
        listener.RecordObservableInstruments();
        var before = dropped;
        for (var index = 0; index < 2048; index++)
            StorageTransferMetrics.RecordStage(0, 0, 1, 1, StorageMetricResult.Completed);
        listener.RecordObservableInstruments();
        Assert.True(dropped > before);
        StorageTransferMetrics.FlushMeasurements();
    }

    /// <summary>
    /// Removes the temporary directory and any content created by the test.
    /// </summary>
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    /// <summary>
    /// Fails a staged read with the outcome requested by the metrics test.
    /// </summary>
    /// <param name="cancelled">Whether to signal cancellation rather than an I/O failure.</param>
    private sealed class FailingSource(bool cancelled) : Stream
    {
        /// <summary>
        /// Whether the stream already returned its first and only successful read.
        /// </summary>
        private bool _read;
        /// <summary>
        /// Produces a single byte on the first read and injects the requested failure on later reads.
        /// </summary>
        /// <param name="buffer">Buffer supplied by the caller.</param>
        /// <param name="cancellationToken">Token supplied by the caller, unused by the fault-injection stream.</param>
        /// <returns>One on the first successful read.</returns>
        /// <exception cref="IOException">When a later read is configured to simulate an I/O failure.</exception>
        /// <exception cref="OperationCanceledException">When a later read is configured to simulate cancellation.</exception>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_read) throw cancelled ? new OperationCanceledException("Cancelled staging.") : new IOException("Failed source.");
            _read = true; buffer.Span[0] = 1; return ValueTask.FromResult(1);
        }
        /// <summary>
        /// Gets a value indicating that the fixture accepts read operations.
        /// </summary>
        public override bool CanRead => true;
        /// <summary>
        /// Gets a value indicating that the fixture does not support seeking.
        /// </summary>
        public override bool CanSeek => false;
        /// <summary>
        /// Gets a value indicating that the fixture does not support writing.
        /// </summary>
        public override bool CanWrite => false;
        /// <summary>
        /// Gets the unsupported length of the fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream length is requested.</exception>
        public override long Length => throw new NotSupportedException();
        /// <summary>
        /// Gets or sets the unsupported position of the nonseekable fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream position is read or changed.</exception>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Flush() => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="origin">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="value">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
