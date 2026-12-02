using System.Globalization;

namespace scp.filestorage.webui.Models;

public sealed class SystemSettingViewModel
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? UpdatedUtc { get; set; }
}

public sealed class UpdateSystemSettingRequestModel { public string Value { get; set; } = string.Empty; }

public sealed record FileTransferSettingsValuesModel
{
    public int MaxConcurrentUploads { get; set; }
    public int MaxConcurrentDownloads { get; set; }
    public long UploadBytesPerSecond { get; set; }
    public long DownloadBytesPerSecond { get; set; }
    public long MinPartSizeBytes { get; set; }
    public long MaxPartSizeBytes { get; set; }
    public bool CleanupEnabled { get; set; }
    public int CompletedTaskRetentionDays { get; set; }
    public int MultipartUploadSessionRetentionDays { get; set; }
    public string CleanupInitialDelay { get; set; } = string.Empty;
    public string CleanupInterval { get; set; } = string.Empty;
    public string LogLevelDefault { get; set; } = string.Empty;
}

public sealed record FileTransferSettingsConstraintsModel
{
    public int MinConcurrency { get; init; }
    public int MaxConcurrency { get; init; }
    public long MinBandwidth { get; init; }
    public long MaxBandwidth { get; init; }
    public long MinPartSize { get; init; }
    public long MaxPartSize { get; init; }
    public int MinRetentionDays { get; init; }
    public int MaxRetentionDays { get; init; }
    public long MaxDelayMilliseconds { get; init; }
    public long MinCleanupIntervalMilliseconds { get; init; }
    public string[] LogLevels { get; init; } = [];
}

public sealed record FileTransferSettingsResponseModel
{
    public FileTransferSettingsValuesModel Settings { get; init; } = new();
    public FileTransferSettingsValuesModel Defaults { get; init; } = new();
    public FileTransferSettingsConstraintsModel Constraints { get; init; } = new();
    public long PersistedRevision { get; init; }
    public long AppliedRevision { get; init; }
    public string Status { get; init; } = string.Empty;
    public string? PublicationError { get; init; }
}

public sealed record FileTransferSettingsUpdateRequestModel(long ExpectedRevision, FileTransferSettingsValuesModel Settings);

public sealed class FileTransferSettingsConflictException(FileTransferSettingsResponseModel current)
    : Exception($"The server settings changed to revision {current.PersistedRevision}. Your draft has been preserved.")
{
    public FileTransferSettingsResponseModel Current { get; } = current;
}

/// <summary>Owns the complete draft, optimistic revision, and duplicate-save guard.</summary>
public sealed class FileTransferSettingsEditorModel
{
    private int _saving;
    public FileTransferSettingsValuesModel Values { get; private set; } = new();
    public FileTransferSettingsConstraintsModel Constraints { get; private set; } = new();
    public long ExpectedRevision { get; private set; }
    public FileTransferSettingsResponseModel? Conflict { get; private set; }
    public ExactByteEditor Upload { get; } = new();
    public ExactByteEditor Download { get; } = new();
    public ExactByteEditor MinimumPart { get; } = new();
    public ExactByteEditor MaximumPart { get; } = new();
    public bool IsSaving => Volatile.Read(ref _saving) != 0;
    public bool TryBeginSave() => Interlocked.CompareExchange(ref _saving, 1, 0) == 0;
    public void EndSave() => Volatile.Write(ref _saving, 0);

    public void Load(FileTransferSettingsResponseModel response)
    {
        Constraints = response.Constraints;
        ExpectedRevision = response.PersistedRevision;
        Conflict = null;
        LoadValues(response.Settings);
    }

    public void LoadDefaults(FileTransferSettingsResponseModel response) => LoadValues(response.Defaults);
    public void PreserveConflict(FileTransferSettingsResponseModel current) => Conflict = current;

    public void ReapplyDraft()
    {
        if (Conflict is null) return;
        ExpectedRevision = Conflict.PersistedRevision;
        Constraints = Conflict.Constraints;
        Conflict = null;
    }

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

    private void LoadValues(FileTransferSettingsValuesModel values)
    {
        Values = values with { };
        Upload.Load(values.UploadBytesPerSecond, Constraints.MinBandwidth, Constraints.MaxBandwidth);
        Download.Load(values.DownloadBytesPerSecond, Constraints.MinBandwidth, Constraints.MaxBandwidth);
        MinimumPart.Load(values.MinPartSizeBytes, Constraints.MinPartSize, Constraints.MaxPartSize);
        MaximumPart.Load(values.MaxPartSizeBytes, Constraints.MinPartSize, Constraints.MaxPartSize);
    }

    private static bool ValidDelay(string text, long maximumMilliseconds, out TimeSpan value) =>
        TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out value) && value >= TimeSpan.Zero &&
        value.Ticks <= (decimal)maximumMilliseconds * TimeSpan.TicksPerMillisecond;
}
