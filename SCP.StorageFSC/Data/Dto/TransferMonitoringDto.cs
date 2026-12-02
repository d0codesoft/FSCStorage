using scp.filestorage.Common;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Data.Dto;

public sealed record TransferConfigurationMonitoring(long PersistedRevision, long AppliedRevision, string Status);

public sealed record TransferDirectionMonitoring(
    int ActiveTransfers, int ConcurrencyLimit, long BandwidthLimit, long BurstCapacityBytes,
    int WaitingOperations, int OutstandingReservations, long OutstandingBytes, long GrantedBytes,
    long ConsumedBytes, long UnusedChargedBytes, long Admitted, long Rejected, long Completed,
    long Failed, long Cancelled, int AvailableSlots, int ExcessTransfers, double MeasuredBytesPerSecond);

public sealed record TransferHistoryPoint(DateTime TimestampUtc, double UploadBytesPerSecond,
    double DownloadBytesPerSecond, long UploadLimit, long DownloadLimit);

public sealed record TransferHealthSnapshot(string Liveness, string Readiness, bool DiagnosticsDegraded,
    IReadOnlyList<string> ReasonCodes, bool StorageWritable, long? TemporaryStorageFreeBytes);

public sealed record TransferMonitoringResponse(string Scope, DateTime UpdatedUtc, DateTime? SampledUtc,
    double SampleIntervalSeconds, TransferConfigurationMonitoring Configuration,
    TransferDirectionMonitoring Upload, TransferDirectionMonitoring Download,
    StorageTransferSnapshot Storage, StorageRecoverySnapshot Recovery, StorageIntegritySnapshot Integrity,
    TransferHealthSnapshot Health, IReadOnlyList<TransferHistoryPoint> History);
