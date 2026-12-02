using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Repositories;
using Serilog.Core;
using Serilog.Events;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace SCP.StorageFSC.Services;

public interface IFileTransferSettingsPublisher
{
    void Publish(FileTransferSettingsValues settings, long revision);
}

public sealed class FileTransferSettingsPublisher(FileTransferLimiter limiter, SystemSettingsRuntimeOptions runtime,
    LoggingLevelSwitch levelSwitch) : IFileTransferSettingsPublisher
{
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
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IFileTransferSettingsPublisher _publisher;
    private readonly ILogger<FileTransferSettingsCoordinator> _logger;
    private readonly Meter _meter = new("FSCStorage.Settings", "1.0");
    private long _persistedRevision = -1;
    private long _appliedRevision = -1;
    private FileTransferSettingsValues? _latest;
    private string? _publicationError;
    private int _disposed;

    public FileTransferSettingsCoordinator(IFileTransferSettingsPublisher publisher, ILogger<FileTransferSettingsCoordinator> logger)
    {
        _publisher = publisher;
        _logger = logger;
        _meter.CreateObservableGauge("fsc.transfer.settings.persisted_revision", () => PersistedRevision);
        _meter.CreateObservableGauge("fsc.transfer.settings.applied_revision", () => AppliedRevision);
        _meter.CreateObservableGauge("fsc.transfer.settings.pending", () => PersistedRevision == AppliedRevision ? 0 : 1);
    }
    public long PersistedRevision => Interlocked.Read(ref _persistedRevision);
    public long AppliedRevision => Interlocked.Read(ref _appliedRevision);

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

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _meter.Dispose();
        _gate.Dispose();
    }
}

public sealed class SettingsPublicationException(FileTransferSettingsResponse response)
    : Exception("Settings were committed, but runtime application is pending reconciliation.")
{
    public FileTransferSettingsResponse Response { get; } = response;
}
