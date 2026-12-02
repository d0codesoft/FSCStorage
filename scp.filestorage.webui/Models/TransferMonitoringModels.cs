using System.Text.Json.Serialization;

namespace scp.filestorage.webui.Models;

public static class TransferMonitoringDisplay
{
    // Radzen generates Unspecified ticks in the series' UTC numeric domain.
    // Treating those ticks as local time applies an incorrect second offset.
    public static string AxisUtc(object value) => value is DateTime timestamp
        ? (timestamp.Kind == DateTimeKind.Unspecified ? timestamp : timestamp.ToUniversalTime())
            .ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
        : string.Empty;
}

public sealed record TransferMonitoringSnapshotModel
{
    public string Scope { get; init; } = string.Empty;
    public DateTime UpdatedUtc { get; init; }
    public DateTime? SampledUtc { get; init; }
    public double SampleIntervalSeconds { get; init; }
    public TransferConfigurationModel Configuration { get; init; } = new();
    public TransferDirectionModel Upload { get; init; } = new();
    public TransferDirectionModel Download { get; init; } = new();
    public IReadOnlyList<TransferHistoryPointModel> History { get; init; } = [];
    public TransferStorageModel? Storage { get; init; }
    public TransferRecoveryModel? Recovery { get; init; }
    public TransferIntegrityModel? Integrity { get; init; }
    public TransferHealthModel Health { get; init; } = new();
    [JsonIgnore] public bool HasMeasuredSample => SampledUtc.HasValue && SampleIntervalSeconds > 0;
}

public sealed record TransferConfigurationModel
{
    public long PersistedRevision { get; init; }
    public long AppliedRevision { get; init; }
    public string Status { get; init; } = "Unknown";
}

public sealed record TransferDirectionModel
{
    public int ActiveTransfers { get; init; }
    public int ConcurrencyLimit { get; init; }
    public long BandwidthLimit { get; init; }
    public long BurstCapacityBytes { get; init; }
    public int WaitingOperations { get; init; }
    public int OutstandingReservations { get; init; }
    public long OutstandingBytes { get; init; }
    public long GrantedBytes { get; init; }
    public long ConsumedBytes { get; init; }
    public long UnusedChargedBytes { get; init; }
    public long Admitted { get; init; }
    public long Rejected { get; init; }
    public long Completed { get; init; }
    public long Failed { get; init; }
    public long Cancelled { get; init; }
    public double MeasuredBytesPerSecond { get; init; }
    public int AvailableSlots { get; init; }
    public int ExcessTransfers { get; init; }
    [JsonIgnore] public double MeasuredMiBPerSecond => MeasuredBytesPerSecond / 1048576d;
    [JsonIgnore] public double LimitMiBPerSecond => BandwidthLimit / 1048576d;
}

public sealed record TransferHistoryPointModel
{
    public DateTime TimestampUtc { get; init; }
    public double UploadBytesPerSecond { get; init; }
    public double DownloadBytesPerSecond { get; init; }
    public long UploadLimit { get; init; }
    public long DownloadLimit { get; init; }
    [JsonIgnore] public double UploadMiBPerSecond => UploadBytesPerSecond / 1048576d;
    [JsonIgnore] public double DownloadMiBPerSecond => DownloadBytesPerSecond / 1048576d;
    [JsonIgnore] public double UploadLimitMiBPerSecond => UploadLimit / 1048576d;
    [JsonIgnore] public double DownloadLimitMiBPerSecond => DownloadLimit / 1048576d;
}

public sealed record TransferStorageModel
{
    public long StagedBytes { get; init; }
    public long HashedBytes { get; init; }
    public long MergedBytes { get; init; }
    public long CommittedPayloadBytes { get; init; }
    public long MultipartPartBytes { get; init; }
    public long DeduplicatedFiles { get; init; }
    public long CommittedFiles { get; init; }
    public long FailedCommits { get; init; }
    public long ActiveTemporaryFiles { get; init; }
    public long ActiveTemporaryBytes { get; init; }
    public long TotalTemporaryFilesCreated { get; init; }
    public long TotalTemporaryFilesDeleted { get; init; }
    public double StagingSeconds { get; init; }
    public double HashingSeconds { get; init; }
    public double MergeSeconds { get; init; }
    public double CommitSeconds { get; init; }
    public long ReclaimedFiles { get; init; }
    public long ReclaimedBytes { get; init; }
}

public sealed record TransferRecoveryModel
{
    public DateTime UpdatedUtc { get; init; }
    public long ReclaimedFiles { get; init; }
    public long ReclaimedBytes { get; init; }
    public int Failures { get; init; }
}

public sealed record TransferIntegrityModel
{
    public DateTime? CheckedUtc { get; init; }
    public bool? IsConsistent { get; init; }
    public long MissingFiles { get; init; }
    public long HashMismatches { get; init; }
    public long SizeMismatches { get; init; }
    public long ReferenceCountMismatches { get; init; }
    public long OrphanFiles { get; init; }
}

public sealed record TransferHealthModel
{
    public string Liveness { get; init; } = "Unknown";
    public string Readiness { get; init; } = "Unknown";
    public bool DiagnosticsDegraded { get; init; }
    public string[] ReasonCodes { get; init; } = [];
    public bool StorageWritable { get; init; }
    public long? TemporaryStorageFreeBytes { get; init; }
}
