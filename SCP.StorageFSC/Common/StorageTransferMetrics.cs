using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Channels;

namespace scp.filestorage.Common;

public sealed record StorageTransferSnapshot(long StagedBytes, long HashedBytes, long MergedBytes,
    long CommittedPayloadBytes, long MultipartPartBytes, long DeduplicatedFiles, long CommittedFiles, long FailedCommits,
    long ActiveTemporaryFiles, long ActiveTemporaryBytes, long TotalTemporaryFilesCreated, long TotalTemporaryFilesDeleted,
    double StagingSeconds, double HashingSeconds, double MergeSeconds, double CommitSeconds, long ReclaimedFiles, long ReclaimedBytes);

internal enum StorageMetricResult { Completed, Failed, Cancelled }
internal enum StorageMetricOperation { Staging, Hashing, Merge, Commit }

/// <summary>
/// Process-local work counters. Stage, part and committed-payload domains overlap and must not be summed as network bytes.
/// Only fixed aggregates and a bounded duration queue are retained; file/tenant identifiers never enter metric state.
/// </summary>
public static class StorageTransferMetrics
{
    private const int MaximumDurationMeasurements = 1024;
    private static readonly Meter Meter = new("FSCStorage.Storage", "1.0");
    private static readonly Histogram<double> StagingDuration = Meter.CreateHistogram<double>("fsc.storage.staging.duration", "s");
    private static readonly Histogram<double> HashingDuration = Meter.CreateHistogram<double>("fsc.storage.hashing.duration", "s");
    private static readonly Histogram<double> MergeDuration = Meter.CreateHistogram<double>("fsc.storage.multipart.assembly.duration", "s");
    private static readonly Histogram<double> CommitDuration = Meter.CreateHistogram<double>("fsc.storage.commit.duration", "s");
    private static readonly Channel<DurationMeasurement> Durations = Channel.CreateBounded<DurationMeasurement>(new BoundedChannelOptions(MaximumDurationMeasurements)
    { FullMode = BoundedChannelFullMode.Wait, SingleReader = false, SingleWriter = false });
    private static long _staged, _hashed, _merged, _committedBytes, _partBytes, _deduplicated, _committed, _failedCommits;
    private static long _temporaryFiles, _temporaryBytes, _created, _deleted, _stagingTicks, _hashingTicks, _mergeTicks, _commitTicks;
    private static long _reclaimedFiles, _reclaimedBytes, _droppedDurations, _listenerFailures;
    private static int _flushing;

    static StorageTransferMetrics()
    {
        Meter.CreateObservableCounter("fsc.storage.staged.bytes", () => Read(ref _staged), "By");
        Meter.CreateObservableCounter("fsc.storage.hashed.bytes", () => Read(ref _hashed), "By");
        Meter.CreateObservableCounter("fsc.storage.multipart.assembled.bytes", () => Read(ref _merged), "By");
        Meter.CreateObservableCounter("fsc.transfer.payload.bytes", () => Read(ref _committedBytes), "By");
        Meter.CreateObservableCounter("fsc.storage.multipart.part.bytes", () => Read(ref _partBytes), "By");
        Meter.CreateObservableCounter("fsc.storage.deduplicated", () => Read(ref _deduplicated));
        Meter.CreateObservableCounter("fsc.storage.committed", () => Read(ref _committed));
        Meter.CreateObservableCounter("fsc.storage.commit.failed", () => Read(ref _failedCommits));
        Meter.CreateObservableGauge("fsc.storage.temporary.files", () => Read(ref _temporaryFiles));
        Meter.CreateObservableGauge("fsc.storage.temporary.bytes", () => { FlushMeasurements(); return Read(ref _temporaryBytes); }, "By");
        Meter.CreateObservableCounter("fsc.storage.temporary.created", () => Read(ref _created));
        Meter.CreateObservableCounter("fsc.storage.temporary.deleted", () => Read(ref _deleted));
        Meter.CreateObservableCounter("fsc.storage.reclaimed.files", () => Read(ref _reclaimedFiles));
        Meter.CreateObservableCounter("fsc.storage.reclaimed.bytes", () => Read(ref _reclaimedBytes), "By");
        Meter.CreateObservableCounter("fsc.storage.duration.dropped", () => Read(ref _droppedDurations));
        Meter.CreateObservableCounter("fsc.storage.telemetry.failures", () => Read(ref _listenerFailures));
    }

    public static StorageTransferSnapshot GetSnapshot()
    {
        FlushMeasurements();
        return new(Read(ref _staged), Read(ref _hashed), Read(ref _merged), Read(ref _committedBytes), Read(ref _partBytes),
            Read(ref _deduplicated), Read(ref _committed), Read(ref _failedCommits), Read(ref _temporaryFiles), Read(ref _temporaryBytes),
            Read(ref _created), Read(ref _deleted), Seconds(Read(ref _stagingTicks)), Seconds(Read(ref _hashingTicks)),
            Seconds(Read(ref _mergeTicks)), Seconds(Read(ref _commitTicks)), Read(ref _reclaimedFiles), Read(ref _reclaimedBytes));
    }

    /// <summary>Called by the monitor sampler/exporter outside application gates. No listener callback runs in storage operations.</summary>
    public static void FlushMeasurements()
    {
        if (Interlocked.Exchange(ref _flushing, 1) != 0) return;
        try
        {
            for (var emitted = 0; emitted < MaximumDurationMeasurements && Durations.Reader.TryRead(out var measurement); emitted++)
            {
                var operation = measurement.Operation switch
                {
                    StorageMetricOperation.Staging => "staging", StorageMetricOperation.Hashing => "hashing",
                    StorageMetricOperation.Merge => "merge", _ => "commit"
                };
                var result = measurement.Result switch { StorageMetricResult.Completed => "completed", StorageMetricResult.Cancelled => "cancelled", _ => "failed" };
                var histogram = measurement.Operation switch
                {
                    StorageMetricOperation.Staging => StagingDuration, StorageMetricOperation.Hashing => HashingDuration,
                    StorageMetricOperation.Merge => MergeDuration, _ => CommitDuration
                };
                try { histogram.Record(Seconds(measurement.Ticks), new KeyValuePair<string, object?>("operation", operation), new KeyValuePair<string, object?>("result", result)); }
                catch (Exception) { Add(ref _listenerFailures, 1); }
            }
        }
        finally { Volatile.Write(ref _flushing, 0); }
    }

    internal static TemporaryFileMeasurement TemporaryCreated()
    {
        Add(ref _created, 1); Add(ref _temporaryFiles, 1);
        return new();
    }

    internal static void RecordStage(long writtenBytes, long hashedBytes, long stageTicks, long hashingTicks, StorageMetricResult result)
    {
        Add(ref _staged, writtenBytes); Add(ref _hashed, hashedBytes);
        Duration(StorageMetricOperation.Staging, stageTicks, result, ref _stagingTicks);
        Duration(StorageMetricOperation.Hashing, hashingTicks, result, ref _hashingTicks);
    }

    internal static void RecordCommit(long payloadBytes, long ticks, bool deduplicated, StorageMetricResult result)
    {
        if (result == StorageMetricResult.Completed)
        {
            Add(ref _committed, 1); Add(ref _committedBytes, payloadBytes);
            if (deduplicated) Add(ref _deduplicated, 1);
        }
        else Add(ref _failedCommits, 1);
        Duration(StorageMetricOperation.Commit, ticks, result, ref _commitTicks);
    }

    internal static void RecordPart(long payloadBytes) => Add(ref _partBytes, payloadBytes);
    internal static void RecordMerge(long payloadBytes, long ticks, StorageMetricResult result)
    {
        Add(ref _merged, payloadBytes);
        Duration(StorageMetricOperation.Merge, ticks, result, ref _mergeTicks);
    }
    internal static void RecordReclaimed(long bytes) { Add(ref _reclaimedFiles, 1); Add(ref _reclaimedBytes, bytes); }

    private static void Duration(StorageMetricOperation operation, long ticks, StorageMetricResult result, ref long totalTicks)
    {
        ticks = Math.Max(0, ticks);
        Add(ref totalTicks, ticks);
        if (!Durations.Writer.TryWrite(new(operation, result, ticks))) Add(ref _droppedDurations, 1);
    }
    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;
    private static long Read(ref long value) => Interlocked.Read(ref value);
    private static void Add(ref long target, long delta)
    {
        if (delta <= 0) return;
        long previous, next;
        do { previous = Read(ref target); next = delta > long.MaxValue - previous ? long.MaxValue : previous + delta; }
        while (Interlocked.CompareExchange(ref target, next, previous) != previous);
    }
    private static void Subtract(ref long target, long delta)
    {
        long previous, next;
        do { previous = Read(ref target); next = Math.Max(0, previous - delta); }
        while (Interlocked.CompareExchange(ref target, next, previous) != previous);
    }

    internal sealed class TemporaryFileMeasurement
    {
        private long _bytes;
        private int _closed;
        internal void Written(int bytes) { Add(ref _bytes, bytes); Add(ref _temporaryBytes, bytes); }
        internal void Close(bool deleted)
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            Subtract(ref _temporaryBytes, Read(ref _bytes)); Subtract(ref _temporaryFiles, 1);
            if (deleted) Add(ref _deleted, 1);
        }
    }
    private readonly record struct DurationMeasurement(StorageMetricOperation Operation, StorageMetricResult Result, long Ticks);
}
