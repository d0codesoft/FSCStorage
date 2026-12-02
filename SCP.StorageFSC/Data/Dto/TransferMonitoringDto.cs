// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Data.Dto;

/// <summary>
/// Compares the persisted transfer settings revision with the current runtime revision.
/// </summary>
/// <param name="PersistedRevision">Revision last saved to the settings repository.</param>
/// <param name="AppliedRevision">Revision last applied to runtime components.</param>
/// <param name="Status">Whether the persisted revision is applied or pending.</param>
public sealed record TransferConfigurationMonitoring(long PersistedRevision, long AppliedRevision, string Status);

/// <summary>
/// Reports admission, bandwidth, and measured traffic for one transfer direction.
/// </summary>
/// <param name="ActiveTransfers">Transfers currently holding a concurrency slot.</param>
/// <param name="ConcurrencyLimit">Maximum number of transfers admitted concurrently.</param>
/// <param name="BandwidthLimit">Configured limit in bytes per second.</param>
/// <param name="BurstCapacityBytes">Maximum burst capacity in bytes.</param>
/// <param name="WaitingOperations">Operations waiting to make progress.</param>
/// <param name="OutstandingReservations">Number of live bandwidth reservations.</param>
/// <param name="OutstandingBytes">Bytes held by live bandwidth reservations.</param>
/// <param name="GrantedBytes">Cumulative bytes granted by reservations.</param>
/// <param name="ConsumedBytes">Cumulative charged bytes consumed by transfers.</param>
/// <param name="UnusedChargedBytes">Cumulative charged bytes unused by the transfer.</param>
/// <param name="Admitted">Cumulative number of admitted transfers.</param>
/// <param name="Rejected">Cumulative number of rejected transfers.</param>
/// <param name="Completed">Cumulative number of completed transfers.</param>
/// <param name="Failed">Cumulative number of failed transfers.</param>
/// <param name="Cancelled">Cumulative number of canceled transfers.</param>
/// <param name="AvailableSlots">Number of concurrency slots available for admission.</param>
/// <param name="ExcessTransfers">Active transfers above a newly lowered concurrency limit.</param>
/// <param name="MeasuredBytesPerSecond">Traffic rate calculated from the latest sample.</param>
public sealed record TransferDirectionMonitoring(
    int ActiveTransfers, int ConcurrencyLimit, long BandwidthLimit, long BurstCapacityBytes,
    int WaitingOperations, int OutstandingReservations, long OutstandingBytes, long GrantedBytes,
    long ConsumedBytes, long UnusedChargedBytes, long Admitted, long Rejected, long Completed,
    long Failed, long Cancelled, int AvailableSlots, int ExcessTransfers, double MeasuredBytesPerSecond);

/// <summary>
/// Summarizes transfer measurements grouped into one history bucket.
/// </summary>
/// <param name="TimestampUtc">UTC timestamp of the most recent sample in the bucket.</param>
/// <param name="UploadBytesPerSecond">Observed upload rate over the bucket.</param>
/// <param name="DownloadBytesPerSecond">Observed download rate over the bucket.</param>
/// <param name="UploadLimit">Upload byte rate limit in the most recent sample.</param>
/// <param name="DownloadLimit">Download byte rate limit in the most recent sample.</param>
public sealed record TransferHistoryPoint(DateTime TimestampUtc, double UploadBytesPerSecond,
    double DownloadBytesPerSecond, long UploadLimit, long DownloadLimit);

/// <summary>
/// Reports readiness and the condition of the storage used by transfers.
/// </summary>
/// <param name="Liveness">Process liveness state.</param>
/// <param name="Readiness">Readiness state derived from configuration, sampling, and storage checks.</param>
/// <param name="DiagnosticsDegraded">Whether health or diagnostic reason codes are present.</param>
/// <param name="ReasonCodes">Machine-readable reasons for diagnostic degradation.</param>
/// <param name="StorageWritable">Whether the most recent probe could write to storage.</param>
/// <param name="TemporaryStorageFreeBytes">Available temporary storage bytes or null when the probe could not determine them.</param>
public sealed record TransferHealthSnapshot(string Liveness, string Readiness, bool DiagnosticsDegraded,
    IReadOnlyList<string> ReasonCodes, bool StorageWritable, long? TemporaryStorageFreeBytes);

/// <summary>
/// Provides a process-level view of live transfers, storage health, and sampled history.
/// </summary>
/// <param name="Scope">Monitoring scope reported by the sampler.</param>
/// <param name="UpdatedUtc">UTC time at which this response was assembled.</param>
/// <param name="SampledUtc">UTC time of the latest traffic sample, or null before the first sample.</param>
/// <param name="SampleIntervalSeconds">Actual elapsed seconds used by the most recent traffic sample.</param>
/// <param name="Configuration">Persisted and applied settings revisions.</param>
/// <param name="Upload">Measurements and configured limits for uploads.</param>
/// <param name="Download">Measurements and configured limits for downloads.</param>
/// <param name="Storage">Snapshot of storage transfer measurements.</param>
/// <param name="Recovery">Snapshot of storage recovery activity.</param>
/// <param name="Integrity">Snapshot of storage integrity diagnostics.</param>
/// <param name="Health">Readiness and diagnostic reasons derived from the current observations.</param>
/// <param name="History">Sample aggregates ordered by ascending UTC timestamp.</param>
public sealed record TransferMonitoringResponse(string Scope, DateTime UpdatedUtc, DateTime? SampledUtc,
    double SampleIntervalSeconds, TransferConfigurationMonitoring Configuration,
    TransferDirectionMonitoring Upload, TransferDirectionMonitoring Download,
    StorageTransferSnapshot Storage, StorageRecoverySnapshot Recovery, StorageIntegritySnapshot Integrity,
    TransferHealthSnapshot Health, IReadOnlyList<TransferHistoryPoint> History);
