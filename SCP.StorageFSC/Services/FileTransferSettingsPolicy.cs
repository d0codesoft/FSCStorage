// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using Serilog.Events;
using System.Globalization;

namespace SCP.StorageFSC.Services;

/// <summary>Authoritative complete-snapshot validation for API, startup and publication.</summary>
public static class FileTransferSettingsPolicy
{
    /// <summary>Gets the validation bounds published for complete runtime settings.</summary>
    public static FileTransferSettingsConstraints Constraints { get; } = new();
    /// <summary>Gets the default complete runtime settings snapshot.</summary>
    public static FileTransferSettingsValues Defaults { get; } = new()
    {
        MaxConcurrentUploads = 4, MaxConcurrentDownloads = 20,
        UploadBytesPerSecond = 50L * 1024 * 1024, DownloadBytesPerSecond = 100L * 1024 * 1024,
        MinPartSizeBytes = 5L * 1024 * 1024, MaxPartSizeBytes = 100L * 1024 * 1024,
        CleanupEnabled = true, CompletedTaskRetentionDays = 30, MultipartUploadSessionRetentionDays = 30,
        CleanupInitialDelay = "00:05:00", CleanupInterval = "1.00:00:00", LogLevelDefault = "Debug"
    };
    /// <summary>Case-insensitive names reserved for complete transfer settings updates.</summary>
    private static readonly HashSet<string> ManagedNames = ToSettings(Defaults).Select(setting => setting.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Checks limits and canonicalizes delay and log-level values across the complete snapshot.</summary>
    /// <param name="settings">Complete runtime settings to validate.</param>
    /// <returns>Validated settings with invariant delays and canonical log-level text.</returns>
    public static FileTransferSettingsValues Validate(FileTransferSettingsValues settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        new FileTransferLimitSettings(settings.MaxConcurrentUploads, settings.MaxConcurrentDownloads,
            settings.UploadBytesPerSecond, settings.DownloadBytesPerSecond).Validate();
        if (settings.MinPartSizeBytes < 1 || settings.MaxPartSizeBytes < settings.MinPartSizeBytes || settings.MaxPartSizeBytes > Constraints.MaxPartSize)
            throw new ArgumentException($"Multipart sizes must satisfy 1 <= minimum <= maximum <= {Constraints.MaxPartSize} bytes.");
        if (settings.CompletedTaskRetentionDays is < 1 or > 365000 || settings.MultipartUploadSessionRetentionDays is < 1 or > 365000)
            throw new ArgumentException("Retention periods must be between 1 and 365000 days.");
        var initial = ParseDelay(settings.CleanupInitialDelay, nameof(settings.CleanupInitialDelay));
        var interval = ParseDelay(settings.CleanupInterval, nameof(settings.CleanupInterval));
        if (settings.CleanupEnabled && interval < TimeSpan.FromMilliseconds(Constraints.MinCleanupIntervalMilliseconds))
            throw new ArgumentException($"Cleanup interval must be at least {Constraints.MinCleanupIntervalMilliseconds} millisecond when cleanup is enabled.");
        if (!Enum.TryParse<LogEventLevel>(settings.LogLevelDefault, true, out var level) || !Enum.IsDefined(level))
            throw new ArgumentException("A defined log level is required.");
        return settings with
        {
            CleanupInitialDelay = initial.ToString("c", CultureInfo.InvariantCulture),
            CleanupInterval = interval.ToString("c", CultureInfo.InvariantCulture),
            LogLevelDefault = level.ToString()
        };
    }

    /// <summary>Parses an invariant delay within the supported bounds.</summary>
    /// <param name="value">Configured delay text.</param>
    /// <param name="name">Setting name used in validation errors.</param>
    /// <returns>Parsed nonnegative delay.</returns>
    private static TimeSpan ParseDelay(string? value, string name)
    {
        if (!TimeSpan.TryParseExact(value, "c", CultureInfo.InvariantCulture, out var delay) || delay < TimeSpan.Zero ||
            delay > TimeSpan.FromMilliseconds(Constraints.MaxDelayMilliseconds))
            throw new ArgumentException($"{name} must be a non-negative invariant TimeSpan no longer than {Constraints.MaxDelayMilliseconds} milliseconds.");
        return delay;
    }

    /// <summary>Parses all managed fields from durable storage and applies complete snapshot validation.</summary>
    /// <param name="settings">Persisted system setting rows containing every managed value.</param>
    /// <returns>Validated typed settings values.</returns>
    public static FileTransferSettingsValues Read(IReadOnlyList<SystemSetting> settings)
    {
        try
        {
            var values = settings.ToDictionary(s => s.Name, s => s.Value, StringComparer.OrdinalIgnoreCase);
            string Value(string name) => values.TryGetValue(name, out var value) ? value : throw new FormatException($"Missing setting {name}.");
            int Int(string name) => int.Parse(Value(name), NumberStyles.None, CultureInfo.InvariantCulture);
            long Long(string name) => long.Parse(Value(name), NumberStyles.None, CultureInfo.InvariantCulture);
            return Validate(new()
            {
                MaxConcurrentUploads = Int(SystemSettingsService.MaxConcurrentUploadsName),
                MaxConcurrentDownloads = Int(SystemSettingsService.MaxConcurrentDownloadsName),
                UploadBytesPerSecond = Long(SystemSettingsService.UploadBytesPerSecondName),
                DownloadBytesPerSecond = Long(SystemSettingsService.DownloadBytesPerSecondName),
                MinPartSizeBytes = Long(SystemSettingsService.MultipartMinPartSizeBytesName),
                MaxPartSizeBytes = Long(SystemSettingsService.MultipartMaxPartSizeBytesName),
                CleanupEnabled = bool.Parse(Value(SystemSettingsService.CleanupEnabledName)),
                CompletedTaskRetentionDays = Int(SystemSettingsService.CleanupCompletedTaskRetentionDaysName),
                MultipartUploadSessionRetentionDays = Int(SystemSettingsService.CleanupMultipartUploadSessionRetentionDaysName),
                CleanupInitialDelay = Value(SystemSettingsService.CleanupInitialDelayName),
                CleanupInterval = Value(SystemSettingsService.CleanupIntervalName),
                LogLevelDefault = Value(SystemSettingsService.LoggingLogLevelDefaultName)
            });
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            throw new InvalidOperationException("Persisted runtime settings are invalid. Correct the stored configuration before startup; values have not been replaced with defaults.", ex);
        }
    }

    /// <summary>Serializes a complete typed snapshot into invariant system setting values.</summary>
    /// <param name="value">Typed runtime settings to convert.</param>
    /// <returns>Managed setting records suitable for persistence.</returns>
    public static IReadOnlyList<SystemSetting> ToSettings(FileTransferSettingsValues value)
    {
        string Number(long number) => number.ToString(CultureInfo.InvariantCulture);
        SystemSetting Setting(string name, string raw) => new() { Name = name, Value = raw, Description = name };
        return
        [
            Setting(SystemSettingsService.MaxConcurrentUploadsName, Number(value.MaxConcurrentUploads)),
            Setting(SystemSettingsService.MaxConcurrentDownloadsName, Number(value.MaxConcurrentDownloads)),
            Setting(SystemSettingsService.UploadBytesPerSecondName, Number(value.UploadBytesPerSecond)),
            Setting(SystemSettingsService.DownloadBytesPerSecondName, Number(value.DownloadBytesPerSecond)),
            Setting(SystemSettingsService.MultipartMinPartSizeBytesName, Number(value.MinPartSizeBytes)),
            Setting(SystemSettingsService.MultipartMaxPartSizeBytesName, Number(value.MaxPartSizeBytes)),
            Setting(SystemSettingsService.CleanupEnabledName, value.CleanupEnabled ? "true" : "false"),
            Setting(SystemSettingsService.CleanupCompletedTaskRetentionDaysName, Number(value.CompletedTaskRetentionDays)),
            Setting(SystemSettingsService.CleanupMultipartUploadSessionRetentionDaysName, Number(value.MultipartUploadSessionRetentionDays)),
            Setting(SystemSettingsService.CleanupInitialDelayName, value.CleanupInitialDelay),
            Setting(SystemSettingsService.CleanupIntervalName, value.CleanupInterval),
            Setting(SystemSettingsService.LoggingLogLevelDefaultName, value.LogLevelDefault)
        ];
    }

    /// <summary>Checks whether a setting belongs to the atomic runtime settings snapshot.</summary>
    /// <param name="name">System setting name to check.</param>
    /// <returns>True if the name is reserved for complete snapshots.</returns>
    public static bool IsManaged(string name) => ManagedNames.Contains(name);
}
