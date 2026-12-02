// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Repositories;
using Serilog.Core;
using Serilog.Events;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace SCP.StorageFSC.Services;

/// <summary>Publishes a complete transfer settings revision to process-local runtime consumers.</summary>
public interface IFileTransferSettingsPublisher
{
    /// <summary>Applies the settings revision to runtime components.</summary>
    /// <param name="settings">Complete settings snapshot to publish.</param>
    /// <param name="revision">Persisted revision associated with the snapshot.</param>
    void Publish(FileTransferSettingsValues settings, long revision);
}

/// <summary>Applies validated transfer settings to admission, cleanup, multipart limits, and logging.</summary>
/// <param name="limiter">Transfer limiter updated by the publisher.</param>
/// <param name="runtime">Runtime store for multipart and cleanup options.</param>
/// <param name="levelSwitch">Switch controlling the default logging level.</param>
public sealed class FileTransferSettingsPublisher(FileTransferLimiter limiter, SystemSettingsRuntimeOptions runtime,
    LoggingLevelSwitch levelSwitch) : IFileTransferSettingsPublisher
{
    /// <summary>Validates the complete snapshot and updates process-local runtime components.</summary>
    /// <param name="settings">Complete desired transfer settings.</param>
    /// <param name="revision">Persisted revision recorded with runtime multipart and cleanup settings.</param>
    public void Publish(FileTransferSettingsValues settings, long revision)
    {
        settings = FileTransferSettingsPolicy.Validate(settings);
        var multipart = new scp.filestorage.Data.Dto.MultipartSettingOptions { MinPartSizeBytes = settings.MinPartSizeBytes, MaxPartSizeBytes = settings.MaxPartSizeBytes };
        var cleanup = new scp.filestorage.Services.FileStorageCleanupOptions
        {
            Enabled = settings.CleanupEnabled, CompletedTaskRetentionDays = settings.CompletedTaskRetentionDays,
            MultipartUploadSessionRetentionDays = settings.MultipartUploadSessionRetentionDays,
            InitialDelay = TimeSpan.ParseExact(settings.CleanupInitialDelay, "c", CultureInfo.InvariantCulture),
            Interval = TimeSpan.ParseExact(settings.CleanupInterval, "c", CultureInfo.InvariantCulture)
        };
        limiter.Update(new(settings.MaxConcurrentUploads, settings.MaxConcurrentDownloads, settings.UploadBytesPerSecond, settings.DownloadBytesPerSecond));
        runtime.Publish(multipart, cleanup, revision);
        levelSwitch.MinimumLevel = Enum.Parse<LogEventLevel>(settings.LogLevelDefault);
    }
}

/// <summary>Singleton publication ordering. No scoped repository or database connection is captured.</summary>
public sealed class FileTransferSettingsCoordinator : IDisposable
{
    /// <summary>Serializes acceptance and publication of persisted revisions.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);
    /// <summary>Component that applies complete configuration snapshots to runtime consumers.</summary>
    private readonly IFileTransferSettingsPublisher _publisher;
    /// <summary>Logger for publication failures and applied revisions.</summary>
    private readonly ILogger<FileTransferSettingsCoordinator> _logger;
    /// <summary>Meter exposing persisted, applied, and pending settings state.</summary>
    private readonly Meter _meter = new("FSCStorage.Settings", "1.0");
    /// <summary>Highest persisted revision seen by the coordinator, or minus one before initialization.</summary>
    private long _persistedRevision = -1;
    /// <summary>Latest successfully published revision, or minus one before publication.</summary>
    private long _appliedRevision = -1;
    /// <summary>Validated values from the highest persisted revision accepted by the coordinator.</summary>
    private FileTransferSettingsValues? _latest;
    /// <summary>User-facing publication failure text while reconciliation is pending.</summary>
    private string? _publicationError;
    /// <summary>Interlocked flag ensuring the meter and gate are disposed once.</summary>
    private int _disposed;

    /// <summary>Initializes revision ordering and registers publication gauges.</summary>
    /// <param name="publisher">Publisher for runtime configuration snapshots.</param>
    /// <param name="logger">Logger for publication results.</param>
    public FileTransferSettingsCoordinator(IFileTransferSettingsPublisher publisher, ILogger<FileTransferSettingsCoordinator> logger)
    {
        _publisher = publisher;
        _logger = logger;
        _meter.CreateObservableGauge("fsc.transfer.settings.persisted_revision", () => PersistedRevision);
        _meter.CreateObservableGauge("fsc.transfer.settings.applied_revision", () => AppliedRevision);
        _meter.CreateObservableGauge("fsc.transfer.settings.pending", () => PersistedRevision == AppliedRevision ? 0 : 1);
    }
    /// <summary>Gets the newest persisted revision observed by the coordinator.</summary>
    public long PersistedRevision => Interlocked.Read(ref _persistedRevision);
    /// <summary>Gets the latest revision applied successfully to runtime components.</summary>
    public long AppliedRevision => Interlocked.Read(ref _appliedRevision);

    /// <summary>Accepts newer persisted settings without replacing them with older input. Retries publication while the persisted revision is ahead.</summary>
    /// <param name="snapshot">Persisted complete settings snapshot to observe.</param>
    /// <param name="cancellationToken">Token used to cancel waiting for the publication gate.</param>
    /// <returns>Current settings, revision numbers, and publication status.</returns>
    public async Task<FileTransferSettingsResponse> ApplyAsync(SystemSettingsSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        var values = FileTransferSettingsPolicy.Read(snapshot.Settings);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (snapshot.Revision > _persistedRevision)
            {
                _latest = values;
                Interlocked.Exchange(ref _persistedRevision, snapshot.Revision);
            }
            if (_appliedRevision < _persistedRevision)
            {
                try
                {
                    _publisher.Publish(_latest!, _persistedRevision);
                    Interlocked.Exchange(ref _appliedRevision, _persistedRevision);
                    _publicationError = null;
                    _logger.LogInformation("Runtime settings revision {Revision} applied.", _appliedRevision);
                }
                catch (Exception ex)
                {
                    _publicationError = "Runtime configuration publication failed; reconciliation is pending.";
                    _logger.LogError(ex, "Runtime settings publication failed. PersistedRevision={PersistedRevision}, AppliedRevision={AppliedRevision}", _persistedRevision, _appliedRevision);
                }
            }
            return new()
            {
                Settings = _latest!, Defaults = FileTransferSettingsPolicy.Defaults, Constraints = FileTransferSettingsPolicy.Constraints,
                PersistedRevision = _persistedRevision, AppliedRevision = _appliedRevision,
                Status = _appliedRevision == _persistedRevision ? "Applied" : "Pending", PublicationError = _publicationError
            };
        }
        finally { _gate.Release(); }
    }

    /// <summary>Releases the publication gate and stops settings metrics.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _meter.Dispose();
        _gate.Dispose();
    }
}

/// <summary>Reports a settings commit whose runtime application remains pending reconciliation.</summary>
/// <param name="response">Response describing committed values and publication status.</param>
public sealed class SettingsPublicationException(FileTransferSettingsResponse response)
    : Exception("Settings were committed, but runtime application is pending reconciliation.")
{
    /// <summary>Gets the settings snapshot and publication state associated with the exception.</summary>
    public FileTransferSettingsResponse Response { get; } = response;
}
