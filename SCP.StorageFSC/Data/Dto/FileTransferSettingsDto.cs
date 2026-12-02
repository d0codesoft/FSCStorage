namespace SCP.StorageFSC.Data.Dto;

public sealed record FileTransferSettingsValues
{
    public required int MaxConcurrentUploads { get; init; }
    public required int MaxConcurrentDownloads { get; init; }
    public required long UploadBytesPerSecond { get; init; }
    public required long DownloadBytesPerSecond { get; init; }
    public required long MinPartSizeBytes { get; init; }
    public required long MaxPartSizeBytes { get; init; }
    public required bool CleanupEnabled { get; init; }
    public required int CompletedTaskRetentionDays { get; init; }
    public required int MultipartUploadSessionRetentionDays { get; init; }
    public required string CleanupInitialDelay { get; init; }
    public required string CleanupInterval { get; init; }
    public required string LogLevelDefault { get; init; }
}

public sealed record FileTransferSettingsUpdateRequest
{
    public required long ExpectedRevision { get; init; }
    public required FileTransferSettingsValues Settings { get; init; }
}

public sealed record FileTransferSettingsConstraints
{
    public int MinConcurrency { get; init; } = 1;
    public int MaxConcurrency { get; init; } = int.MaxValue;
    public long MinBandwidth { get; init; } = 1;
    public long MaxBandwidth { get; init; } = long.MaxValue;
    public long MinPartSize { get; init; } = 1;
    public long MaxPartSize { get; init; } = long.MaxValue - 1024 * 1024;
    public int MinRetentionDays { get; init; } = 1;
    public int MaxRetentionDays { get; init; } = 365000;
    public long MaxDelayMilliseconds { get; init; } = 4294967294;
    public int MinCleanupIntervalMilliseconds { get; init; } = 1;
    public string[] LogLevels { get; init; } = Enum.GetNames<Serilog.Events.LogEventLevel>();
}

public sealed record FileTransferSettingsResponse
{
    public required FileTransferSettingsValues Settings { get; init; }
    public required FileTransferSettingsValues Defaults { get; init; }
    public required FileTransferSettingsConstraints Constraints { get; init; }
    public required long PersistedRevision { get; init; }
    public required long AppliedRevision { get; init; }
    public required string Status { get; init; }
    public string? PublicationError { get; init; }
}
