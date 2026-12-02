// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Data.Dto;

/// <summary>
/// Contains the configuration applied together as one revision of transfer and cleanup settings.
/// </summary>
public sealed record FileTransferSettingsValues
{
    /// <summary>
    /// Gets or initializes the maximum concurrent upload count.
    /// </summary>
    public required int MaxConcurrentUploads { get; init; }
    /// <summary>
    /// Gets or initializes the maximum concurrent download count.
    /// </summary>
    public required int MaxConcurrentDownloads { get; init; }
    /// <summary>
    /// Gets or initializes the aggregate upload limit in bytes per second.
    /// </summary>
    public required long UploadBytesPerSecond { get; init; }
    /// <summary>
    /// Gets or initializes the aggregate download limit in bytes per second.
    /// </summary>
    public required long DownloadBytesPerSecond { get; init; }
    /// <summary>
    /// Gets or initializes the minimum nominal multipart part size in bytes.
    /// </summary>
    public required long MinPartSizeBytes { get; init; }
    /// <summary>
    /// Gets or initializes the maximum nominal multipart part size in bytes.
    /// </summary>
    public required long MaxPartSizeBytes { get; init; }
    /// <summary>
    /// Gets or initializes whether scheduled storage cleanup runs.
    /// </summary>
    public required bool CleanupEnabled { get; init; }
    /// <summary>
    /// Gets or initializes the number of days to retain completed background task records.
    /// </summary>
    public required int CompletedTaskRetentionDays { get; init; }
    /// <summary>
    /// Gets or initializes the number of days to retain multipart session records.
    /// </summary>
    public required int MultipartUploadSessionRetentionDays { get; init; }
    /// <summary>
    /// Gets or initializes the duration before the cleanup service first runs, represented as a time-span string.
    /// </summary>
    public required string CleanupInitialDelay { get; init; }
    /// <summary>
    /// Gets or initializes the time-span string controlling the delay between cleanup runs.
    /// </summary>
    public required string CleanupInterval { get; init; }
    /// <summary>
    /// Gets or initializes the configured minimum log level by name.
    /// </summary>
    public required string LogLevelDefault { get; init; }
}

/// <summary>
/// Submits an atomic replacement of managed file transfer settings.
/// </summary>
public sealed record FileTransferSettingsUpdateRequest
{
    /// <summary>
    /// Gets or initializes the persisted revision the caller expects to update.
    /// </summary>
    public required long ExpectedRevision { get; init; }
    /// <summary>
    /// Gets or initializes the complete replacement settings for the new revision.
    /// </summary>
    public required FileTransferSettingsValues Settings { get; init; }
}

/// <summary>
/// Advertises validation limits for the managed transfer setting fields.
/// </summary>
public sealed record FileTransferSettingsConstraints
{
    /// <summary>
    /// Gets or initializes the lower bound on concurrent operations.
    /// </summary>
    public int MinConcurrency { get; init; } = 1;
    /// <summary>
    /// Gets or initializes the upper bound on concurrent operations.
    /// </summary>
    public int MaxConcurrency { get; init; } = int.MaxValue;
    /// <summary>
    /// Gets or initializes the lower bound on configured bytes per second.
    /// </summary>
    public long MinBandwidth { get; init; } = 1;
    /// <summary>
    /// Gets or initializes the upper bound on configured bytes per second.
    /// </summary>
    public long MaxBandwidth { get; init; } = long.MaxValue;
    /// <summary>
    /// Gets or initializes the lower bound on nominal part size in bytes.
    /// </summary>
    public long MinPartSize { get; init; } = 1;
    /// <summary>
    /// Gets or initializes the upper bound on nominal part size in bytes.
    /// </summary>
    public long MaxPartSize { get; init; } = long.MaxValue - 1024 * 1024;
    /// <summary>
    /// Gets or initializes the minimum allowed retention period in days.
    /// </summary>
    public int MinRetentionDays { get; init; } = 1;
    /// <summary>
    /// Gets or initializes the maximum allowed retention period in days.
    /// </summary>
    public int MaxRetentionDays { get; init; } = 365000;
    /// <summary>
    /// Gets or initializes the maximum delay the cleanup scheduler can accept, in milliseconds.
    /// </summary>
    public long MaxDelayMilliseconds { get; init; } = 4294967294;
    /// <summary>
    /// Gets or initializes the minimum period between cleanup runs, in milliseconds.
    /// </summary>
    public int MinCleanupIntervalMilliseconds { get; init; } = 1;
    /// <summary>
    /// Gets or initializes the recognized names for the minimum log level.
    /// </summary>
    public string[] LogLevels { get; init; } = Enum.GetNames<Serilog.Events.LogEventLevel>();
}

/// <summary>
/// Reports persisted configuration and whether its revision is in effect.
/// </summary>
public sealed record FileTransferSettingsResponse
{
    /// <summary>
    /// Gets or initializes the settings in the persisted revision.
    /// </summary>
    public required FileTransferSettingsValues Settings { get; init; }
    /// <summary>
    /// Gets or initializes the fallback values supplied for managed settings.
    /// </summary>
    public required FileTransferSettingsValues Defaults { get; init; }
    /// <summary>
    /// Gets or initializes the validation bounds for replacement settings.
    /// </summary>
    public required FileTransferSettingsConstraints Constraints { get; init; }
    /// <summary>
    /// Gets or initializes the current persisted revision.
    /// </summary>
    public required long PersistedRevision { get; init; }
    /// <summary>
    /// Gets or initializes the revision last applied to runtime components.
    /// </summary>
    public required long AppliedRevision { get; init; }
    /// <summary>
    /// Gets or initializes the status of runtime publication.
    /// </summary>
    public required string Status { get; init; }
    /// <summary>
    /// Gets or initializes the publication failure message, or null when no failure is reported.
    /// </summary>
    public string? PublicationError { get; init; }
}
