// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Globalization;

namespace scp.filestorage.webui.Models;

/// <summary>Represents a named server setting and its timestamps for administrative editing.</summary>
public sealed class SystemSettingViewModel
{
    /// <summary>Gets or sets the key identifying the persisted setting.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Gets or sets the server's textual representation of the setting value.</summary>
    public string Value { get; set; } = string.Empty;
    /// <summary>Gets or sets the explanation of the setting shown in the administration interface.</summary>
    public string? Description { get; set; }
    /// <summary>Gets or sets the UTC creation time returned for the entity.</summary>
    public DateTime CreatedUtc { get; set; }
    /// <summary>Gets or sets the UTC time of the latest available update.</summary>
    public DateTime? UpdatedUtc { get; set; }
}

/// <summary>Carries text submitted when updating one server setting.</summary>
public sealed class UpdateSystemSettingRequestModel { /** <summary>Gets or sets the replacement text submitted for a named setting.</summary> */ public string Value { get; set; } = string.Empty; }

/// <summary>Holds the transfer, multipart, cleanup and logging values saved as one revision.</summary>
public sealed record FileTransferSettingsValuesModel
{
    /// <summary>Gets or sets the admission limit for simultaneous uploads.</summary>
    public int MaxConcurrentUploads { get; set; }
    /// <summary>Gets or sets the admission limit for simultaneous downloads.</summary>
    public int MaxConcurrentDownloads { get; set; }
    /// <summary>Gets or sets the upload rate in bytes per second.</summary>
    public long UploadBytesPerSecond { get; set; }
    /// <summary>Gets or sets the download rate in bytes per second.</summary>
    public long DownloadBytesPerSecond { get; set; }
    /// <summary>Gets or sets the configured minimum multipart part size in bytes.</summary>
    public long MinPartSizeBytes { get; set; }
    /// <summary>Gets or sets the configured maximum multipart part size in bytes.</summary>
    public long MaxPartSizeBytes { get; set; }
    /// <summary>Gets or sets whether the server is configured to run storage cleanup.</summary>
    public bool CleanupEnabled { get; set; }
    /// <summary>Gets or sets the number of days completed background tasks are retained.</summary>
    public int CompletedTaskRetentionDays { get; set; }
    /// <summary>Gets or sets the number of days multipart session records are retained by the cleanup worker.</summary>
    public int MultipartUploadSessionRetentionDays { get; set; }
    /// <summary>Gets or sets the configured duration before the cleanup worker first runs.</summary>
    public string CleanupInitialDelay { get; set; } = string.Empty;
    /// <summary>Gets or sets the configured duration between cleanup passes.</summary>
    public string CleanupInterval { get; set; } = string.Empty;
    /// <summary>Gets or sets the server's configured default logging level name.</summary>
    public string LogLevelDefault { get; set; } = string.Empty;
}

/// <summary>Describes allowed configuration bounds advertised by the server.</summary>
public sealed record FileTransferSettingsConstraintsModel
{
    /// <summary>Gets or sets the smallest simultaneous transfer limit accepted by the server.</summary>
    public int MinConcurrency { get; init; }
    /// <summary>Gets or sets the largest simultaneous transfer limit accepted by the server.</summary>
    public int MaxConcurrency { get; init; }
    /// <summary>Gets or sets the smallest bandwidth value accepted by the server, in bytes per second.</summary>
    public long MinBandwidth { get; init; }
    /// <summary>Gets or sets the largest bandwidth value accepted by the server, in bytes per second.</summary>
    public long MaxBandwidth { get; init; }
    /// <summary>Gets or sets the smallest part size accepted by configuration validation, in bytes.</summary>
    public long MinPartSize { get; init; }
    /// <summary>Gets or sets the largest part size accepted by configuration validation, in bytes.</summary>
    public long MaxPartSize { get; init; }
    /// <summary>Gets or sets the minimum allowed retention duration, in days.</summary>
    public int MinRetentionDays { get; init; }
    /// <summary>Gets or sets the maximum allowed retention duration, in days.</summary>
    public int MaxRetentionDays { get; init; }
    /// <summary>Gets or sets the maximum configured cleanup delay or interval in milliseconds.</summary>
    public long MaxDelayMilliseconds { get; init; }
    /// <summary>Gets or sets the minimum enabled cleanup interval in milliseconds.</summary>
    public long MinCleanupIntervalMilliseconds { get; init; }
    /// <summary>Gets or sets the logging level names accepted by the server.</summary>
    public string[] LogLevels { get; init; } = [];
}

/// <summary>Combines server values, defaults, constraints and publication state in one snapshot.</summary>
public sealed record FileTransferSettingsResponseModel
{
    /// <summary>Gets or sets the complete set of transfer and cleanup values for the revision.</summary>
    public FileTransferSettingsValuesModel Settings { get; init; } = new();
    /// <summary>Gets or sets the server-provided initial values available for restoring the editor draft.</summary>
    public FileTransferSettingsValuesModel Defaults { get; init; } = new();
    /// <summary>Gets or sets the server's permitted configuration ranges and choices.</summary>
    public FileTransferSettingsConstraintsModel Constraints { get; init; } = new();
    /// <summary>Gets or sets the revision most recently committed to the settings database.</summary>
    public long PersistedRevision { get; init; }
    /// <summary>Gets or sets the revision currently active in the running process.</summary>
    public long AppliedRevision { get; init; }
    /// <summary>Gets or sets the publication state reported by the settings endpoint.</summary>
    public string Status { get; init; } = string.Empty;
    /// <summary>Gets or sets the explanation for a publication problem, when reported.</summary>
    public string? PublicationError { get; init; }
}

/// <summary>Carries an edited configuration and the revision that must still be current.</summary>
/// <param name="ExpectedRevision">The revision that must match the server's current revision for the save to proceed.</param>
/// <param name="Settings">The complete set of transfer and cleanup values for the revision.</param>
public sealed record FileTransferSettingsUpdateRequestModel(long ExpectedRevision, FileTransferSettingsValuesModel Settings);

/// <summary>Returns the latest server snapshot when an optimistic configuration save conflicts with a newer update.</summary>
/// <param name="current">Server snapshot to retain for conflict resolution.</param>
public sealed class FileTransferSettingsConflictException(FileTransferSettingsResponseModel current)
    : Exception($"The server settings changed to revision {current.PersistedRevision}. Your draft has been preserved.")
{
    /// <summary>Gets the latest server snapshot returned with the revision conflict.</summary>
    public FileTransferSettingsResponseModel Current { get; } = current;
}

/// <summary>Owns the complete draft, optimistic revision, and duplicate-save guard.</summary>
public sealed class FileTransferSettingsEditorModel
{
    /// <summary>State used to prevent overlapping saves from this editor.</summary>
    private int _saving;
    /// <summary>Gets or sets the editable transfer settings values awaiting submission.</summary>
    public FileTransferSettingsValuesModel Values { get; private set; } = new();
    /// <summary>Gets or sets the server's permitted configuration ranges and choices.</summary>
    public FileTransferSettingsConstraintsModel Constraints { get; private set; } = new();
    /// <summary>Gets or sets the revision that must match the server's current revision for the save to proceed.</summary>
    public long ExpectedRevision { get; private set; }
    /// <summary>Gets or sets the latest conflicting server snapshot, if the current draft is stale.</summary>
    public FileTransferSettingsResponseModel? Conflict { get; private set; }
    /// <summary>Gets the exact-byte editor for the upload bandwidth setting.</summary>
    public ExactByteEditor Upload { get; } = new();
    /// <summary>Gets the exact-byte editor for the download bandwidth setting.</summary>
    public ExactByteEditor Download { get; } = new();
    /// <summary>Gets the exact-byte editor for the multipart minimum size.</summary>
    public ExactByteEditor MinimumPart { get; } = new();
    /// <summary>Gets the exact-byte editor for the multipart maximum size.</summary>
    public ExactByteEditor MaximumPart { get; } = new();
    /// <summary>Gets whether an editor save is in progress.</summary>
    public bool IsSaving => Volatile.Read(ref _saving) != 0;
    /// <summary>Claims the in-progress state for a settings write.</summary>
    /// <returns>True when this caller acquires the editor's save state.</returns>
    public bool TryBeginSave() => Interlocked.CompareExchange(ref _saving, 1, 0) == 0;
    /// <summary>Releases the in-progress state when a settings request finishes.</summary>
    public void EndSave() => Volatile.Write(ref _saving, 0);

    /// <summary>Applies a server snapshot to the editor and resolves its current revision and bounds.</summary>
    /// <param name="response">Server snapshot to use as the editing base.</param>
    public void Load(FileTransferSettingsResponseModel response)
    {
        Constraints = response.Constraints;
        ExpectedRevision = response.PersistedRevision;
        Conflict = null;
        LoadValues(response.Settings);
    }

    /// <summary>Places server defaults in the draft for review before saving.</summary>
    /// <param name="response">Server snapshot containing the default values and supported bounds.</param>
    public void LoadDefaults(FileTransferSettingsResponseModel response) => LoadValues(response.Defaults);
    /// <summary>Records the newer server snapshot while retaining the user's draft.</summary>
    /// <param name="current">Server snapshot to retain for conflict resolution.</param>
    public void PreserveConflict(FileTransferSettingsResponseModel current) => Conflict = current;

    /// <summary>Updates the draft's expected revision from the conflicting snapshot.</summary>
    public void ReapplyDraft()
    {
        if (Conflict is null) return;
        ExpectedRevision = Conflict.PersistedRevision;
        Constraints = Conflict.Constraints;
        Conflict = null;
    }

    /// <summary>Validates all draft values and creates one revisioned request when they are within bounds.</summary>
    /// <param name="request">Revisioned update request when all draft values are valid.</param>
    /// <param name="error">Validation message when the draft cannot be submitted.</param>
    /// <returns>True when a request can be built from the edited values.</returns>
    public bool TryCreateRequest(out FileTransferSettingsUpdateRequestModel? request, out string? error)
    {
        request = null;
        if (Conflict is not null) { error = "Load current values or reapply your draft before saving."; return false; }
        var c = Constraints;
        if (!Upload.Validate(c.MinBandwidth, c.MaxBandwidth) || !Download.Validate(c.MinBandwidth, c.MaxBandwidth) ||
            !MinimumPart.Validate(c.MinPartSize, c.MaxPartSize) || !MaximumPart.Validate(c.MinPartSize, c.MaxPartSize))
        { error = "Correct the byte values shown below."; return false; }
        if (MinimumPart.Bytes > MaximumPart.Bytes)
        { error = "Minimum part size cannot exceed maximum part size."; return false; }
        if (Values.MaxConcurrentUploads < c.MinConcurrency || Values.MaxConcurrentUploads > c.MaxConcurrency ||
            Values.MaxConcurrentDownloads < c.MinConcurrency || Values.MaxConcurrentDownloads > c.MaxConcurrency)
        { error = $"Concurrency must be between {c.MinConcurrency} and {c.MaxConcurrency}."; return false; }
        if (Values.CompletedTaskRetentionDays < c.MinRetentionDays || Values.CompletedTaskRetentionDays > c.MaxRetentionDays ||
            Values.MultipartUploadSessionRetentionDays < c.MinRetentionDays || Values.MultipartUploadSessionRetentionDays > c.MaxRetentionDays)
        { error = $"Retention must be between {c.MinRetentionDays} and {c.MaxRetentionDays} days."; return false; }
        if (!ValidDelay(Values.CleanupInitialDelay, c.MaxDelayMilliseconds, out var initial) ||
            !ValidDelay(Values.CleanupInterval, c.MaxDelayMilliseconds, out var interval) ||
            Values.CleanupEnabled && interval.Ticks < (decimal)c.MinCleanupIntervalMilliseconds * TimeSpan.TicksPerMillisecond)
        { error = $"Enter valid cleanup durations within the server limit. The enabled cleanup interval must be at least {c.MinCleanupIntervalMilliseconds} milliseconds."; return false; }
        var logLevel = c.LogLevels.FirstOrDefault(level => level.Equals(Values.LogLevelDefault, StringComparison.OrdinalIgnoreCase));
        if (logLevel is null) { error = "Select a supported log level."; return false; }
        var snapshot = Values with
        {
            UploadBytesPerSecond = Upload.Bytes, DownloadBytesPerSecond = Download.Bytes,
            MinPartSizeBytes = MinimumPart.Bytes, MaxPartSizeBytes = MaximumPart.Bytes,
            CleanupInitialDelay = initial.ToString("c", CultureInfo.InvariantCulture),
            CleanupInterval = interval.ToString("c", CultureInfo.InvariantCulture), LogLevelDefault = logLevel
        };
        request = new(ExpectedRevision, snapshot);
        error = null;
        return true;
    }

    /// <summary>Copies settings into the editable draft and synchronizes the byte inputs.</summary>
    /// <param name="values">Complete set of transfer settings to copy into the draft.</param>
    private void LoadValues(FileTransferSettingsValuesModel values)
    {
        Values = values with { };
        Upload.Load(values.UploadBytesPerSecond, Constraints.MinBandwidth, Constraints.MaxBandwidth);
        Download.Load(values.DownloadBytesPerSecond, Constraints.MinBandwidth, Constraints.MaxBandwidth);
        MinimumPart.Load(values.MinPartSizeBytes, Constraints.MinPartSize, Constraints.MaxPartSize);
        MaximumPart.Load(values.MaxPartSizeBytes, Constraints.MinPartSize, Constraints.MaxPartSize);
    }

    /// <summary>Validates the configured duration against the server's millisecond bound.</summary>
    /// <param name="text">User-entered invariant numeric text or configured duration, as applicable.</param>
    /// <param name="maximumMilliseconds">Largest permitted delay in milliseconds.</param>
    /// <param name="value">Parsed duration when the text is valid.</param>
    /// <returns>True when the supplied text represents an allowed TimeSpan.</returns>
    private static bool ValidDelay(string text, long maximumMilliseconds, out TimeSpan value) =>
        TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out value) && value >= TimeSpan.Zero &&
        value.Ticks <= (decimal)maximumMilliseconds * TimeSpan.TicksPerMillisecond;
}
