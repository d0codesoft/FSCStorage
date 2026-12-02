// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Channels;

namespace scp.filestorage.Common;

/// <summary>Returns cumulative process storage measurements and current counts of owned temporary files.</summary>
/// <param name="StagedBytes">The cumulative number of bytes written to temporary staging files.</param>
/// <param name="HashedBytes">The cumulative number of bytes processed by staging checksums.</param>
/// <param name="MergedBytes">The cumulative number of bytes assembled from multipart uploads.</param>
/// <param name="CommittedPayloadBytes">The cumulative logical payload bytes registered by successful commits.</param>
/// <param name="MultipartPartBytes">The cumulative number of bytes registered as multipart parts.</param>
/// <param name="DeduplicatedFiles">The number of commits that reused existing physical content.</param>
/// <param name="CommittedFiles">The number of successful file commits.</param>
/// <param name="FailedCommits">The number of file commits reported as failed.</param>
/// <param name="ActiveTemporaryFiles">The number of currently owned temporary staging files.</param>
/// <param name="ActiveTemporaryBytes">The bytes currently accounted for owned temporary staging files.</param>
/// <param name="TotalTemporaryFilesCreated">The cumulative count of observed temporary file creations.</param>
/// <param name="TotalTemporaryFilesDeleted">The cumulative count of observed temporary file deletions.</param>
/// <param name="StagingSeconds">The accumulated staging time in seconds.</param>
/// <param name="HashingSeconds">The accumulated hashing time in seconds.</param>
/// <param name="MergeSeconds">The accumulated multipart assembly time in seconds.</param>
/// <param name="CommitSeconds">The accumulated commit time in seconds.</param>
/// <param name="ReclaimedFiles">The count of temporary or orphan artifacts removed by recovery.</param>
/// <param name="ReclaimedBytes">The content bytes reclaimed by storage cleanup.</param>
public sealed record StorageTransferSnapshot(long StagedBytes, long HashedBytes, long MergedBytes,
    long CommittedPayloadBytes, long MultipartPartBytes, long DeduplicatedFiles, long CommittedFiles, long FailedCommits,
    long ActiveTemporaryFiles, long ActiveTemporaryBytes, long TotalTemporaryFilesCreated, long TotalTemporaryFilesDeleted,
    double StagingSeconds, double HashingSeconds, double MergeSeconds, double CommitSeconds, long ReclaimedFiles, long ReclaimedBytes);

/// <summary>Classifies the outcome included in a storage duration measurement.</summary>
internal enum StorageMetricResult { /** <summary>The measured storage operation completed successfully.</summary> */ Completed, /** <summary>The measured storage operation failed before completing.</summary> */ Failed, /** <summary>The measured storage operation ended because it was cancelled.</summary> */ Cancelled }
/// <summary>Identifies which stage contributes a storage duration measurement.</summary>
internal enum StorageMetricOperation { /** <summary>Measures request or local stream data written to its staging artifact.</summary> */ Staging, /** <summary>Measures work spent calculating content fingerprints.</summary> */ Hashing, /** <summary>Measures assembly of uploaded parts into verified content.</summary> */ Merge, /** <summary>Measures publication of staged content and its metadata outcome.</summary> */ Commit }

/// <summary>
/// Process-local work counters. Stage, part and committed-payload domains overlap and must not be summed as network bytes.
/// Only fixed aggregates and a bounded duration queue are retained; file/tenant identifiers never enter metric state.
/// </summary>
public static class StorageTransferMetrics
{
    /// <summary>Maximum number of duration records retained pending delivery to listeners.</summary>
    private const int MaximumDurationMeasurements = 1024;
    /// <summary>Instrumentation source publishing storage counters and histograms.</summary>
    private static readonly Meter Meter = new("FSCStorage.Storage", "1.0");
    /// <summary>Histogram receiving times spent creating verified staging artifacts.</summary>
    private static readonly Histogram<double> StagingDuration = Meter.CreateHistogram<double>("fsc.storage.staging.duration", "s");
    /// <summary>Histogram receiving content hashing durations.</summary>
    private static readonly Histogram<double> HashingDuration = Meter.CreateHistogram<double>("fsc.storage.hashing.duration", "s");
    /// <summary>Histogram receiving multipart assembly durations.</summary>
    private static readonly Histogram<double> MergeDuration = Meter.CreateHistogram<double>("fsc.storage.multipart.assembly.duration", "s");
    /// <summary>Histogram receiving storage commit durations.</summary>
    private static readonly Histogram<double> CommitDuration = Meter.CreateHistogram<double>("fsc.storage.commit.duration", "s");
    /// <summary>Bounded channel holding observations until they can be delivered outside storage locks.</summary>
    private static readonly Channel<DurationMeasurement> Durations = Channel.CreateBounded<DurationMeasurement>(new BoundedChannelOptions(MaximumDurationMeasurements)
    { FullMode = BoundedChannelFullMode.Wait, SingleReader = false, SingleWriter = false });
    /// <summary>Byte and file totals accumulated for identified storage and commit operations.</summary>
    private static long _staged, _hashed, _merged, _committedBytes, _partBytes, _deduplicated, _committed, _failedCommits;
    /// <summary>Active and cumulative temporary file counters together with stopwatch durations for the storage stages.</summary>
    private static long _temporaryFiles, _temporaryBytes, _created, _deleted, _stagingTicks, _hashingTicks, _mergeTicks, _commitTicks;
    /// <summary>Recovery totals and diagnostic counts for observations dropped or rejected by listeners.</summary>
    private static long _reclaimedFiles, _reclaimedBytes, _droppedDurations, _listenerFailures;
    /// <summary>Interlocked gate preventing overlapping flush loops.</summary>
    private static int _flushing;

    /// <summary>Initializes a new instance of the StorageTransferMetrics class.</summary>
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

    /// <summary>Reads the current storage totals and flushes queued duration observations.</summary>
    /// <returns>Latest process storage totals with elapsed durations expressed in seconds.</returns>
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

    /// <summary>Starts measuring a newly created temporary file and increments its active count.</summary>
    /// <returns>Handle used to add bytes and release the owned gauge contribution.</returns>
    internal static TemporaryFileMeasurement TemporaryCreated()
    {
        Add(ref _created, 1); Add(ref _temporaryFiles, 1);
        return new();
    }

    /// <summary>Accumulates staged and hashed byte counts and records both elapsed durations.</summary>
    /// <param name="writtenBytes">Bytes successfully written during the staging attempt.</param>
    /// <param name="hashedBytes">Bytes processed by checksum calculation during the staging attempt.</param>
    /// <param name="stageTicks">Elapsed staging time in monotonic stopwatch ticks.</param>
    /// <param name="hashingTicks">Elapsed checksum processing time in monotonic stopwatch ticks.</param>
    /// <param name="result">Outcome attached to the elapsed storage measurement.</param>
    internal static void RecordStage(long writtenBytes, long hashedBytes, long stageTicks, long hashingTicks, StorageMetricResult result)
    {
        Add(ref _staged, writtenBytes); Add(ref _hashed, hashedBytes);
        Duration(StorageMetricOperation.Staging, stageTicks, result, ref _stagingTicks);
        Duration(StorageMetricOperation.Hashing, hashingTicks, result, ref _hashingTicks);
    }

    /// <summary>Records the logical outcome, deduplication count, payload size and duration of a commit attempt.</summary>
    /// <param name="payloadBytes">Logical content bytes associated with the operation.</param>
    /// <param name="ticks">Elapsed duration in stopwatch ticks.</param>
    /// <param name="deduplicated">Whether a successful commit reused an existing content object.</param>
    /// <param name="result">Outcome attached to the elapsed storage measurement.</param>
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

    /// <summary>Accumulates the physical payload size registered for a multipart part.</summary>
    /// <param name="payloadBytes">Logical content bytes associated with the operation.</param>
    internal static void RecordPart(long payloadBytes) => Add(ref _partBytes, payloadBytes);
    /// <summary>Accumulates the bytes processed by multipart assembly and its duration.</summary>
    /// <param name="payloadBytes">Logical content bytes associated with the operation.</param>
    /// <param name="ticks">Elapsed duration in stopwatch ticks.</param>
    /// <param name="result">Outcome attached to the elapsed storage measurement.</param>
    internal static void RecordMerge(long payloadBytes, long ticks, StorageMetricResult result)
    {
        Add(ref _merged, payloadBytes);
        Duration(StorageMetricOperation.Merge, ticks, result, ref _mergeTicks);
    }
    /// <summary>Accounts for a file removed by storage recovery and the bytes reclaimed.</summary>
    /// <param name="bytes">Number of bytes removed along with the reclaimed file.</param>
    internal static void RecordReclaimed(long bytes) { Add(ref _reclaimedFiles, 1); Add(ref _reclaimedBytes, bytes); }

    /// <summary>Increases the aggregate duration and queues a measurement for later delivery to listeners.</summary>
    /// <param name="operation">Storage stage whose duration is being accounted for.</param>
    /// <param name="ticks">Elapsed duration in stopwatch ticks.</param>
    /// <param name="result">Outcome attached to the elapsed storage measurement.</param>
    /// <param name="totalTicks">Accumulator to update for the storage stage's recorded durations.</param>
    private static void Duration(StorageMetricOperation operation, long ticks, StorageMetricResult result, ref long totalTicks)
    {
        ticks = Math.Max(0, ticks);
        Add(ref totalTicks, ticks);
        if (!Durations.Writer.TryWrite(new(operation, result, ticks))) Add(ref _droppedDurations, 1);
    }
    /// <summary>Converts monotonic stopwatch ticks to seconds using the platform frequency.</summary>
    /// <param name="ticks">Elapsed duration in stopwatch ticks.</param>
    /// <returns>Duration in seconds represented by the supplied stopwatch ticks.</returns>
    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;
    /// <summary>Reads a counter atomically while background writers may update it.</summary>
    /// <param name="value">Counter storage to read atomically.</param>
    /// <returns>Current atomic value of the specified counter.</returns>
    private static long Read(ref long value) => Interlocked.Read(ref value);
    /// <summary>Atomically increases a counter by a positive delta with saturation at the maximum long value.</summary>
    /// <param name="target">Counter or gauge to update atomically.</param>
    /// <param name="delta">Byte or operation quantity to apply to the current counter.</param>
    private static void Add(ref long target, long delta)
    {
        if (delta <= 0) return;
        long previous, next;
        do { previous = Read(ref target); next = delta > long.MaxValue - previous ? long.MaxValue : previous + delta; }
        while (Interlocked.CompareExchange(ref target, next, previous) != previous);
    }
    /// <summary>Atomically decrements a gauge without allowing it to become negative.</summary>
    /// <param name="target">Counter or gauge to update atomically.</param>
    /// <param name="delta">Byte or operation quantity to apply to the current counter.</param>
    private static void Subtract(ref long target, long delta)
    {
        long previous, next;
        do { previous = Read(ref target); next = Math.Max(0, previous - delta); }
        while (Interlocked.CompareExchange(ref target, next, previous) != previous);
    }

    /// <summary>Tracks the active gauge contribution of one owned temporary file until it closes.</summary>
    internal sealed class TemporaryFileMeasurement
    {
        /// <summary>Number of bytes this file currently contributes to the active gauge.</summary>
        private long _bytes;
        /// <summary>Interlocked marker ensuring one close accounts for the file.</summary>
        private int _closed;
        /// <summary>Adds newly staged bytes to the file's owned contribution and the active gauge.</summary>
        /// <param name="bytes">New bytes written to the temporary artifact.</param>
        internal void Written(int bytes) { Add(ref _bytes, bytes); Add(ref _temporaryBytes, bytes); }
        /// <summary>Releases the active file and byte gauges once and records successful reclamation when supplied.</summary>
        /// <param name="deleted">Whether close also removed the temporary artifact from disk.</param>
        internal void Close(bool deleted)
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            Subtract(ref _temporaryBytes, Read(ref _bytes)); Subtract(ref _temporaryFiles, 1);
            if (deleted) Add(ref _deleted, 1);
        }
    }
    /// <summary>Carries the operation, outcome and monotonic duration of one queued measurement.</summary>
    /// <param name="Operation">Storage stage associated with the elapsed measurement.</param>
    /// <param name="Result">Outcome attached to the elapsed storage measurement.</param>
    /// <param name="Ticks">Elapsed duration in stopwatch ticks.</param>
    private readonly record struct DurationMeasurement(StorageMetricOperation Operation, StorageMetricResult Result, long Ticks);
}
