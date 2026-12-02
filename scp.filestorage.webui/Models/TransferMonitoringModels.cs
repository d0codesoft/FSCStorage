// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Text.Json.Serialization;

namespace scp.filestorage.webui.Models;

/// <summary>Formats values used by the transfer monitoring chart.</summary>
public static class TransferMonitoringDisplay
{
    // Radzen generates Unspecified ticks in the series' UTC numeric domain.
    // Treating those ticks as local time applies an incorrect second offset.
    /// <summary>Formats chart timestamps as hour, minute and second values in the UTC series domain.</summary>
    /// <param name="value">Chart axis value, ordinarily a UTC series timestamp.</param>
    /// <returns>Formatted UTC chart label, or an empty string for a non-date value.</returns>
    public static string AxisUtc(object value) => value is DateTime timestamp
        ? (timestamp.Kind == DateTimeKind.Unspecified ? timestamp : timestamp.ToUniversalTime())
            .ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
        : string.Empty;
}

/// <summary>Aggregates process transfer counters, sampled throughput and storage diagnostics returned by the monitoring endpoint.</summary>
public sealed record TransferMonitoringSnapshotModel
{
    /// <summary>Gets or sets the scope covered by the reported process measurements.</summary>
    public string Scope { get; init; } = string.Empty;
    /// <summary>Gets or sets the UTC time of the latest available update.</summary>
    public DateTime UpdatedUtc { get; init; }
    /// <summary>Gets or sets the UTC timestamp of the latest completed throughput sample, when available.</summary>
    public DateTime? SampledUtc { get; init; }
    /// <summary>Gets or sets the elapsed time in seconds used to calculate the latest measured rates.</summary>
    public double SampleIntervalSeconds { get; init; }
    /// <summary>Gets or sets the persisted and applied revision state for the running process.</summary>
    public TransferConfigurationModel Configuration { get; init; } = new();
    /// <summary>Gets or sets upload capacity and counters for the running process.</summary>
    public TransferDirectionModel Upload { get; init; } = new();
    /// <summary>Gets or sets download capacity and counters for the running process.</summary>
    public TransferDirectionModel Download { get; init; } = new();
    /// <summary>Gets or sets the returned throughput observations for the selected monitoring window.</summary>
    public IReadOnlyList<TransferHistoryPointModel> History { get; init; } = [];
    /// <summary>Gets or sets the latest staging, merge and commit measurements, when provided.</summary>
    public TransferStorageModel? Storage { get; init; }
    /// <summary>Gets or sets the latest recovery summary, when provided.</summary>
    public TransferRecoveryModel? Recovery { get; init; }
    /// <summary>Gets or sets the latest available integrity check counters.</summary>
    public TransferIntegrityModel? Integrity { get; init; }
    /// <summary>Gets or sets the process and storage readiness indicators.</summary>
    public TransferHealthModel Health { get; init; } = new();
    /// <summary>Gets whether the snapshot includes a timestamp and positive interval for measured throughput.</summary>
    [JsonIgnore] public bool HasMeasuredSample => SampledUtc.HasValue && SampleIntervalSeconds > 0;
}

/// <summary>Shows how the persisted configuration revision compares with the active revision.</summary>
public sealed record TransferConfigurationModel
{
    /// <summary>Gets or sets the revision most recently committed to the settings database.</summary>
    public long PersistedRevision { get; init; }
    /// <summary>Gets or sets the revision currently active in the running process.</summary>
    public long AppliedRevision { get; init; }
    /// <summary>Gets or sets the reported relationship between persisted and active configuration revisions.</summary>
    public string Status { get; init; } = "Unknown";
}

/// <summary>Represents current capacity, throughput and process counters for one direction of file transfer.</summary>
public sealed record TransferDirectionModel
{
    /// <summary>Gets or sets the number of transfers currently holding admission slots.</summary>
    public int ActiveTransfers { get; init; }
    /// <summary>Gets or sets the configured number of slots in this direction.</summary>
    public int ConcurrencyLimit { get; init; }
    /// <summary>Gets or sets the configured shared rate for this direction in bytes per second.</summary>
    public long BandwidthLimit { get; init; }
    /// <summary>Gets or sets the limiter's configured burst capacity in bytes.</summary>
    public long BurstCapacityBytes { get; init; }
    /// <summary>Gets or sets the number of pending byte-budget operations.</summary>
    public int WaitingOperations { get; init; }
    /// <summary>Gets or sets the number of grants that have not been completed or released.</summary>
    public int OutstandingReservations { get; init; }
    /// <summary>Gets or sets the byte total reserved by grants still outstanding.</summary>
    public long OutstandingBytes { get; init; }
    /// <summary>Gets or sets the cumulative bytes granted by the limiter since process start.</summary>
    public long GrantedBytes { get; init; }
    /// <summary>Gets or sets the cumulative application body bytes accounted as used.</summary>
    public long ConsumedBytes { get; init; }
    /// <summary>Gets or sets the part of granted bytes that stayed charged without being consumed.</summary>
    public long UnusedChargedBytes { get; init; }
    /// <summary>Gets or sets the number of transfers granted a slot since process start.</summary>
    public long Admitted { get; init; }
    /// <summary>Gets or sets the number of admission failures since process start.</summary>
    public long Rejected { get; init; }
    /// <summary>Gets or sets the number of transfers that reported successful completion.</summary>
    public long Completed { get; init; }
    /// <summary>Gets or sets the number of transfers that reported failure.</summary>
    public long Failed { get; init; }
    /// <summary>Gets or sets the number of transfers that reported cancellation.</summary>
    public long Cancelled { get; init; }
    /// <summary>Gets or sets the sampled application body rate in bytes per second.</summary>
    public double MeasuredBytesPerSecond { get; init; }
    /// <summary>Gets or sets the number of slots that can currently admit transfers.</summary>
    public int AvailableSlots { get; init; }
    /// <summary>Gets or sets the number of active transfers above the applied concurrency limit.</summary>
    public int ExcessTransfers { get; init; }
    /// <summary>Gets the sampled application body rate converted to MiB per second.</summary>
    [JsonIgnore] public double MeasuredMiBPerSecond => MeasuredBytesPerSecond / 1048576d;
    /// <summary>Gets the configured bandwidth converted to MiB per second.</summary>
    [JsonIgnore] public double LimitMiBPerSecond => BandwidthLimit / 1048576d;
}

/// <summary>Stores measured and configured rates for one timestamp in the process history.</summary>
public sealed record TransferHistoryPointModel
{
    /// <summary>Gets or sets the UTC timestamp assigned to the history point.</summary>
    public DateTime TimestampUtc { get; init; }
    /// <summary>Gets or sets the upload rate in bytes per second.</summary>
    public double UploadBytesPerSecond { get; init; }
    /// <summary>Gets or sets the download rate in bytes per second.</summary>
    public double DownloadBytesPerSecond { get; init; }
    /// <summary>Gets or sets the configured upload rate sampled at this point in bytes per second.</summary>
    public long UploadLimit { get; init; }
    /// <summary>Gets or sets the configured download rate sampled at this point in bytes per second.</summary>
    public long DownloadLimit { get; init; }
    /// <summary>Gets the observed upload rate converted to MiB per second.</summary>
    [JsonIgnore] public double UploadMiBPerSecond => UploadBytesPerSecond / 1048576d;
    /// <summary>Gets the observed download rate converted to MiB per second.</summary>
    [JsonIgnore] public double DownloadMiBPerSecond => DownloadBytesPerSecond / 1048576d;
    /// <summary>Gets the configured upload limit converted to MiB per second.</summary>
    [JsonIgnore] public double UploadLimitMiBPerSecond => UploadLimit / 1048576d;
    /// <summary>Gets the configured download limit converted to MiB per second.</summary>
    [JsonIgnore] public double DownloadLimitMiBPerSecond => DownloadLimit / 1048576d;
}

/// <summary>Shows process-level staging, hashing, merge, commit and cleanup counters.</summary>
public sealed record TransferStorageModel
{
    /// <summary>Gets or sets the cumulative number of bytes written to temporary staging files.</summary>
    public long StagedBytes { get; init; }
    /// <summary>Gets or sets the cumulative number of bytes processed by staging checksums.</summary>
    public long HashedBytes { get; init; }
    /// <summary>Gets or sets the cumulative number of bytes assembled from multipart uploads.</summary>
    public long MergedBytes { get; init; }
    /// <summary>Gets or sets the cumulative logical payload bytes registered by successful commits.</summary>
    public long CommittedPayloadBytes { get; init; }
    /// <summary>Gets or sets the cumulative number of bytes registered as multipart parts.</summary>
    public long MultipartPartBytes { get; init; }
    /// <summary>Gets or sets the number of commits that reused existing physical content.</summary>
    public long DeduplicatedFiles { get; init; }
    /// <summary>Gets or sets the number of successful file commits.</summary>
    public long CommittedFiles { get; init; }
    /// <summary>Gets or sets the number of file commits reported as failed.</summary>
    public long FailedCommits { get; init; }
    /// <summary>Gets or sets the number of currently owned temporary staging files.</summary>
    public long ActiveTemporaryFiles { get; init; }
    /// <summary>Gets or sets the bytes currently accounted for owned temporary staging files.</summary>
    public long ActiveTemporaryBytes { get; init; }
    /// <summary>Gets or sets the cumulative count of observed temporary file creations.</summary>
    public long TotalTemporaryFilesCreated { get; init; }
    /// <summary>Gets or sets the cumulative count of observed temporary file deletions.</summary>
    public long TotalTemporaryFilesDeleted { get; init; }
    /// <summary>Gets or sets the accumulated staging time in seconds.</summary>
    public double StagingSeconds { get; init; }
    /// <summary>Gets or sets the accumulated hashing time in seconds.</summary>
    public double HashingSeconds { get; init; }
    /// <summary>Gets or sets the accumulated multipart assembly time in seconds.</summary>
    public double MergeSeconds { get; init; }
    /// <summary>Gets or sets the accumulated commit time in seconds.</summary>
    public double CommitSeconds { get; init; }
    /// <summary>Gets or sets the count of temporary or orphan artifacts removed by recovery.</summary>
    public long ReclaimedFiles { get; init; }
    /// <summary>Gets or sets the content bytes reclaimed by storage cleanup.</summary>
    public long ReclaimedBytes { get; init; }
}

/// <summary>Reports the latest recovery pass and its reclaimed storage totals.</summary>
public sealed record TransferRecoveryModel
{
    /// <summary>Gets or sets the UTC time of the latest available update.</summary>
    public DateTime UpdatedUtc { get; init; }
    /// <summary>Gets or sets the count of temporary or orphan artifacts removed by recovery.</summary>
    public long ReclaimedFiles { get; init; }
    /// <summary>Gets or sets the content bytes reclaimed by storage cleanup.</summary>
    public long ReclaimedBytes { get; init; }
    /// <summary>Gets or sets the count of recovery errors reported for the latest pass.</summary>
    public int Failures { get; init; }
}

/// <summary>Reports findings from the latest available consistency check.</summary>
public sealed record TransferIntegrityModel
{
    /// <summary>Gets or sets the UTC time of the most recent integrity check, when available.</summary>
    public DateTime? CheckedUtc { get; init; }
    /// <summary>Gets or sets whether the integrity check found storage and metadata consistent.</summary>
    public bool? IsConsistent { get; init; }
    /// <summary>Gets or sets the number of referenced files missing from physical storage.</summary>
    public long MissingFiles { get; init; }
    /// <summary>Gets or sets the number of existing files whose computed digest differs from metadata.</summary>
    public long HashMismatches { get; init; }
    /// <summary>Gets or sets the number of files whose actual length differs from metadata.</summary>
    public long SizeMismatches { get; init; }
    /// <summary>Gets or sets the number of content records whose reference counts disagree with linked files.</summary>
    public long ReferenceCountMismatches { get; init; }
    /// <summary>Gets or sets the number of physical files reported without a corresponding active reference.</summary>
    public long OrphanFiles { get; init; }
}

/// <summary>Reports liveness, readiness and storage conditions for the running process.</summary>
public sealed record TransferHealthModel
{
    /// <summary>Gets or sets the reported liveness condition of the process.</summary>
    public string Liveness { get; init; } = "Unknown";
    /// <summary>Gets or sets the reported ability of the process to accept requests.</summary>
    public string Readiness { get; init; } = "Unknown";
    /// <summary>Gets or sets whether the process reported degraded storage or sampling diagnostics.</summary>
    public bool DiagnosticsDegraded { get; init; }
    /// <summary>Gets or sets the status codes explaining the current diagnostic conditions.</summary>
    public string[] ReasonCodes { get; init; } = [];
    /// <summary>Gets or sets whether the cached probe found storage writable.</summary>
    public bool StorageWritable { get; init; }
    /// <summary>Gets or sets the free space in bytes reported for the configured temporary storage location, when available.</summary>
    public long? TemporaryStorageFreeBytes { get; init; }
}
