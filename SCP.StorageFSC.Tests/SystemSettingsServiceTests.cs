// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.Services;
using Serilog.Core;
using Serilog.Events;
using Microsoft.AspNetCore.Http;
using SCP.StorageFSC.Controllers;
using Microsoft.Extensions.Logging.Abstractions;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises administrator access, settings validation, revision-aware mutation, and initialization of runtime transfer limits.
/// </summary>
public sealed class SystemSettingsServiceTests
{
    /// <summary>
    /// Verifies that web administrators can use system settings without an API-token tenant context.
    /// </summary>
    [Fact]
    public async Task SettingsOperations_AllowAuthenticatedWebAdministratorWithoutApiTenantContext()
    {
        await using var limiter = new FileTransferLimiter(4, 20, 1024, 1024);
        var accessor = new AdminCurrentTenantAccessor { Current = null };
        var http = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = AuthController.CreatePrincipal(Guid.CreateVersion7(), "Administrator", [scp.filestorage.Data.Models.SystemRoles.Administrator])
            }
        };
        using var coordinator = Coordinator(limiter);
        var sut = new SystemSettingsService(new InMemorySystemSettingRepository(), accessor, coordinator, http);

        var settings = await sut.GetAllAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(settings);
    }

    /// <summary>
    /// Verifies that a user without administrative access cannot perform the selected settings operation.
    /// </summary>
    /// <param name="operation">Settings operation attempted under a nonadministrator context.</param>
    [Theory]
    [InlineData("list")]
    [InlineData("read")]
    [InlineData("update")]
    public async Task SettingsOperations_RequireAdministrator(string operation)
    {
        await using var limiter = new FileTransferLimiter(4, 20, 1024, 1024);
        var repository = new InMemorySystemSettingRepository();
        var accessor = new AdminCurrentTenantAccessor { Current = new CurrentTenantContext { IsAdmin = false } };
        using var coordinator = Coordinator(limiter);
        var sut = new SystemSettingsService(repository, accessor, coordinator);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(async () =>
        {
            if (operation == "list")
                await sut.GetAllAsync(TestContext.Current.CancellationToken);
            else if (operation == "read")
                await sut.GetByNameAsync(SystemSettingsService.MaxConcurrentUploadsName, TestContext.Current.CancellationToken);
            else
                await sut.UpdateAsync(SystemSettingsService.MaxConcurrentUploadsName,
                    new UpdateSystemSettingRequest { Value = "100" }, TestContext.Current.CancellationToken);
        });
        Assert.Equal(4, limiter.CurrentSettings.MaxConcurrentUploads);
    }

    /// <summary>
    /// Verifies that managed transfer settings cannot be changed through the single-setting update path.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_WhenManagedSetting_RequiresAtomicRevisionAwareEndpoint()
    {
        await using var limiter = new FileTransferLimiter(
            maxConcurrentUploads: 4,
            maxConcurrentDownloads: 20,
            uploadBytesPerSecond: 50L * 1024 * 1024,
            downloadBytesPerSecond: 100L * 1024 * 1024);
        var repository = new InMemorySystemSettingRepository();
        await SeedDefaultsAsync(repository, TestContext.Current.CancellationToken);
        var sut = CreateService(repository, limiter);

        await Assert.ThrowsAsync<ArgumentException>(() => sut.UpdateAsync(
            SystemSettingsService.MaxConcurrentUploadsName,
            new UpdateSystemSettingRequest { Value = "8" },
            TestContext.Current.CancellationToken));

        Assert.Equal("4", (await repository.GetByNameAsync(SystemSettingsService.MaxConcurrentUploadsName, TestContext.Current.CancellationToken))!.Value);
        Assert.Equal(4, limiter.CurrentSettings.MaxConcurrentUploads);
        Assert.Equal(20, limiter.CurrentSettings.MaxConcurrentDownloads);
    }

    /// <summary>
    /// Verifies that a malformed setting value is rejected with an argument error.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_WhenValueIsInvalid_ThrowsArgumentException()
    {
        await using var limiter = new FileTransferLimiter(
            maxConcurrentUploads: 4,
            maxConcurrentDownloads: 20,
            uploadBytesPerSecond: 50L * 1024 * 1024,
            downloadBytesPerSecond: 100L * 1024 * 1024);
        using var coordinator = Coordinator(limiter);
        var sut = new SystemSettingsService(new InMemorySystemSettingRepository(), new AdminCurrentTenantAccessor(), coordinator);

        await Assert.ThrowsAsync<ArgumentException>(() => sut.UpdateAsync(
            SystemSettingsService.UploadBytesPerSecondName,
            new UpdateSystemSettingRequest { Value = "0" },
            TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that initialization applies persisted settings to the transfer limiter.
    /// </summary>
    [Fact]
    public async Task LoadFileTransferLimiterSettingsAsync_AppliesPersistedSettings()
    {
        await using var limiter = new FileTransferLimiter(
            maxConcurrentUploads: 4,
            maxConcurrentDownloads: 20,
            uploadBytesPerSecond: 50L * 1024 * 1024,
            downloadBytesPerSecond: 100L * 1024 * 1024);
        var repository = new InMemorySystemSettingRepository();
        await SeedDefaultsAsync(repository, TestContext.Current.CancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.MaxConcurrentDownloadsName,
            Value = "30",
            Description = "Maximum number of concurrent downloads."
        }, TestContext.Current.CancellationToken);
        var runtimeOptions = new SystemSettingsRuntimeOptions();
        var levelSwitch = new LoggingLevelSwitch(LogEventLevel.Debug);
        using var coordinator = new FileTransferSettingsCoordinator(new FileTransferSettingsPublisher(limiter, runtimeOptions, levelSwitch), NullLogger<FileTransferSettingsCoordinator>.Instance);
        var sut = new SystemSettingsService(repository, new AdminCurrentTenantAccessor(), coordinator);

        await sut.LoadFileTransferLimiterSettingsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(30, limiter.CurrentSettings.MaxConcurrentDownloads);
        Assert.Equal(5L * 1024 * 1024, runtimeOptions.Multipart.MinPartSizeBytes);
        Assert.True(runtimeOptions.Cleanup.Enabled);
        Assert.Equal(LogEventLevel.Debug, levelSwitch.MinimumLevel);
    }

    /// <summary>
    /// Constructs an administrator service with the selected repository and transfer limiter.
    /// </summary>
    /// <param name="repository">Settings repository used by the service.</param>
    /// <param name="limiter">Limiter that receives the runtime settings.</param>
    /// <returns>Service ready to run a settings operation under an administrator context.</returns>
    private static SystemSettingsService CreateService(
        ISystemSettingRepository repository,
        FileTransferLimiter limiter)
    {
        return new SystemSettingsService(
            repository,
            new AdminCurrentTenantAccessor(),
            Coordinator(limiter));
    }

    /// <summary>
    /// Creates a publisher and coordinator for applying settings to the fixture limiter.
    /// </summary>
    /// <param name="limiter">Limiter whose runtime settings are updated.</param>
    /// <returns>Coordinator for the fixture's revisioned settings.</returns>
    private static FileTransferSettingsCoordinator Coordinator(FileTransferLimiter limiter) => new(
        new FileTransferSettingsPublisher(limiter, new SystemSettingsRuntimeOptions(), new LoggingLevelSwitch(LogEventLevel.Debug)),
        NullLogger<FileTransferSettingsCoordinator>.Instance);

    /// <summary>
    /// Populates the settings repository with the fixture's starting transfer and storage values.
    /// </summary>
    /// <param name="repository">Repository receiving the test rows.</param>
    /// <param name="cancellationToken">Cancellation token forwarded to the repository.</param>
    private static async Task SeedDefaultsAsync(
        ISystemSettingRepository repository,
        CancellationToken cancellationToken)
    {
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.MaxConcurrentUploadsName,
            Value = "4",
            Description = "Maximum number of concurrent uploads."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.MaxConcurrentDownloadsName,
            Value = "20",
            Description = "Maximum number of concurrent downloads."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.UploadBytesPerSecondName,
            Value = (50L * 1024 * 1024).ToString(),
            Description = "Total upload speed limit in bytes per second."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.DownloadBytesPerSecondName,
            Value = (100L * 1024 * 1024).ToString(),
            Description = "Total download speed limit in bytes per second."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.MultipartMinPartSizeBytesName,
            Value = (5L * 1024 * 1024).ToString(),
            Description = "Minimum multipart upload part size in bytes."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.MultipartMaxPartSizeBytesName,
            Value = (100L * 1024 * 1024).ToString(),
            Description = "Maximum multipart upload part size in bytes."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.CleanupEnabledName,
            Value = "true",
            Description = "Enables cleanup."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.CleanupCompletedTaskRetentionDaysName,
            Value = "30",
            Description = "Task retention."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.CleanupMultipartUploadSessionRetentionDaysName,
            Value = "30",
            Description = "Multipart retention."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.CleanupInitialDelayName,
            Value = "00:05:00",
            Description = "Initial delay."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.CleanupIntervalName,
            Value = "1.00:00:00",
            Description = "Interval."
        }, cancellationToken);
        await repository.UpsertAsync(new SystemSetting
        {
            Name = SystemSettingsService.LoggingLogLevelDefaultName,
            Value = "Debug",
            Description = "Log level."
        }, cancellationToken);
    }

    /// <summary>
    /// Provides the system settings tests with an administrative tenant context.
    /// </summary>
    private sealed class AdminCurrentTenantAccessor : ICurrentTenantAccessor
    {
        /// <summary>
        /// Gets or sets the identity exposed by the fixture's tenant accessor.
        /// </summary>
        public CurrentTenantContext? Current { get; set; } = new()
        {
            IsAdmin = true
        };

        /// <summary>
        /// Reads the tenant context installed by the fixture.
        /// </summary>
        /// <returns>The selected test tenant context.</returns>
        /// <exception cref="UnauthorizedAccessException">When the fixture has no current tenant.</exception>
        public CurrentTenantContext GetRequired()
        {
            return Current ?? throw new UnauthorizedAccessException("Current tenant is required.");
        }
    }

    /// <summary>
    /// Keeps settings in memory for service validation and startup tests.
    /// </summary>
    private sealed class InMemorySystemSettingRepository : ISystemSettingRepository
    {
        /// <summary>
        /// Settings keyed by case-insensitive name in the in-memory repository.
        /// </summary>
        private readonly Dictionary<string, SystemSetting> _settings = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>
        /// Current version of the transfer settings snapshot in the fixture.
        /// </summary>
        private long _revision;

        /// <summary>
        /// Fills missing managed settings with default values before capturing the current fixture revision.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Settings snapshot at the current fixture revision.</returns>
        public Task<SystemSettingsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            foreach (var setting in FileTransferSettingsPolicy.ToSettings(FileTransferSettingsPolicy.Defaults))
                _settings.TryAdd(setting.Name, setting);
            return Task.FromResult(new SystemSettingsSnapshot(_revision, _settings.Values.ToArray()));
        }

        /// <summary>
        /// Checks the expected revision, applies the provided settings, and advances the fixture revision.
        /// </summary>
        /// <param name="expectedRevision">Revision the caller expects to replace.</param>
        /// <param name="settings">Settings to store at the next revision.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Snapshot at the newly committed fixture revision.</returns>
        /// <exception cref="SettingsRevisionConflictException">When the requested revision differs from the fixture revision.</exception>
        public async Task<SystemSettingsSnapshot> SaveSnapshotAsync(long expectedRevision, IReadOnlyList<SystemSetting> settings, CancellationToken cancellationToken = default)
        {
            if (_revision != expectedRevision) throw new SettingsRevisionConflictException();
            foreach (var setting in settings) await UpsertAsync(setting, cancellationToken);
            _revision++;
            return await GetSnapshotAsync(cancellationToken);
        }

        /// <summary>
        /// Copies the current fixture settings to an array.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Snapshot of the setting records held by the fixture.</returns>
        public Task<IReadOnlyList<SystemSetting>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<SystemSetting>>(_settings.Values.ToArray());
        }

        /// <summary>
        /// Finds a fixture setting by case-insensitive name.
        /// </summary>
        /// <param name="name">Name to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Matching setting, or null if the name is absent.</returns>
        public Task<SystemSetting?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            _settings.TryGetValue(name, out var setting);
            return Task.FromResult(setting);
        }

        /// <summary>
        /// Adds a fixture setting or updates the value, description, and update time of the existing record.
        /// </summary>
        /// <param name="setting">Setting name and values to persist.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public Task UpsertAsync(SystemSetting setting, CancellationToken cancellationToken = default)
        {
            if (_settings.TryGetValue(setting.Name, out var existing))
            {
                existing.Value = setting.Value;
                existing.Description = setting.Description;
                existing.MarkUpdated();
            }
            else
            {
                _settings[setting.Name] = setting;
            }

            return Task.CompletedTask;
        }
    }
}
