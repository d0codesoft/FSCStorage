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

public sealed class SystemSettingsServiceTests
{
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

    private static SystemSettingsService CreateService(
        ISystemSettingRepository repository,
        FileTransferLimiter limiter)
    {
        return new SystemSettingsService(
            repository,
            new AdminCurrentTenantAccessor(),
            Coordinator(limiter));
    }

    private static FileTransferSettingsCoordinator Coordinator(FileTransferLimiter limiter) => new(
        new FileTransferSettingsPublisher(limiter, new SystemSettingsRuntimeOptions(), new LoggingLevelSwitch(LogEventLevel.Debug)),
        NullLogger<FileTransferSettingsCoordinator>.Instance);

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

    private sealed class AdminCurrentTenantAccessor : ICurrentTenantAccessor
    {
        public CurrentTenantContext? Current { get; set; } = new()
        {
            IsAdmin = true
        };

        public CurrentTenantContext GetRequired()
        {
            return Current ?? throw new UnauthorizedAccessException("Current tenant is required.");
        }
    }

    private sealed class InMemorySystemSettingRepository : ISystemSettingRepository
    {
        private readonly Dictionary<string, SystemSetting> _settings = new(StringComparer.OrdinalIgnoreCase);
        private long _revision;

        public Task<SystemSettingsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            foreach (var setting in FileTransferSettingsPolicy.ToSettings(FileTransferSettingsPolicy.Defaults))
                _settings.TryAdd(setting.Name, setting);
            return Task.FromResult(new SystemSettingsSnapshot(_revision, _settings.Values.ToArray()));
        }

        public async Task<SystemSettingsSnapshot> SaveSnapshotAsync(long expectedRevision, IReadOnlyList<SystemSetting> settings, CancellationToken cancellationToken = default)
        {
            if (_revision != expectedRevision) throw new SettingsRevisionConflictException();
            foreach (var setting in settings) await UpsertAsync(setting, cancellationToken);
            _revision++;
            return await GetSnapshotAsync(cancellationToken);
        }

        public Task<IReadOnlyList<SystemSetting>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<SystemSetting>>(_settings.Values.ToArray());
        }

        public Task<SystemSetting?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            _settings.TryGetValue(name, out var setting);
            return Task.FromResult(setting);
        }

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
