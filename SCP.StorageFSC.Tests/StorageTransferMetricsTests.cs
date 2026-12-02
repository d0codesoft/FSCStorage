using scp.filestorage.Common;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Tests;

[CollectionDefinition("Storage metrics", DisableParallelization = true)]
public sealed class StorageMetricsCollection { }

[Collection("Storage metrics")]
public sealed class StorageTransferMetricsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-storage-metrics", Guid.NewGuid().ToString("N"));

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

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private sealed class FailingSource(bool cancelled) : Stream
    {
        private bool _read;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_read) throw cancelled ? new OperationCanceledException("Cancelled staging.") : new IOException("Failed source.");
            _read = true; buffer.Span[0] = 1; return ValueTask.FromResult(1);
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
