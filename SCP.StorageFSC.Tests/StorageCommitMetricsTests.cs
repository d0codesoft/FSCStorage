// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using scp.filestorage.Common;
using scp.filestorage.Data.Handlers;
using scp.filestorage.Services;
using scp.filestorage.Data.Dto;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.Data.Schema;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;
using System.Data;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises storage commit metrics and multipart deduplication using a filesystem and SQLite fixture.
/// </summary>
[Collection("Storage metrics")]
public sealed class StorageCommitMetricsTests : IAsyncDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-commit-metrics", Guid.NewGuid().ToString("N"));
    /// <summary>
    /// Transfer limiter configured to leave bandwidth unrestricted for commit metric assertions.
    /// </summary>
    private readonly FileTransferLimiter _limiter = new(4, 20, long.MaxValue, long.MaxValue);
    /// <summary>
    /// Gets the path of this fixture's SQLite database.
    /// </summary>
    private string DatabasePath => Path.Combine(_root, "storage.db");

    /// <summary>
    /// Verifies that multipart deduplication records the existing stored object's paths in the completed session.
    /// </summary>
    [Fact]
    public async Task MultipartDedup_CompletedPathsComeFromAuthoritativeStoredObject()
    {
        var ct = TestContext.Current.CancellationToken;
        var files = await ServiceAsync();
        var first = await files.SaveFileAsync(Request("hello"u8.ToArray()), ct);
        Assert.True(first.Success);
        var factory = new Factory(DatabasePath);
        var storedFiles = new StoredFileRepository(factory);
        var stored = await storedFiles.GetByIdAsync(first.File!.StoredFileId, ct);
        var accessor = new Accessor(new CurrentTenantContext { TenantId = first.File.TenantId, CanWrite = true, CanRead = true, IsAdmin = true });
        var authorization = new Authorization(accessor);
        var paths = new ApplicationPaths { BasePath = _root, DataPath = Path.Combine(_root, "data"), TempPath = Path.Combine(_root, "temp"), LogsPath = Path.Combine(_root, "logs") };
        var options = new SystemSettingsRuntimeOptions(); options.UpdateMultipart(new() { MinPartSizeBytes = 1, MaxPartSizeBytes = 10 });
        var sessions = new MultipartUploadSessionRepository(factory);
        var parts = new MultipartUploadPartRepository(factory);
        var multipart = new FileStorageMultipartService(sessions, parts, new Queue(), _limiter, options, paths,
            NullLogger<FileStorageMultipartService>.Instance, authorization, storedFiles);
        var init = await multipart.InitAsync(new InitMultipartUploadRequestDto
        { TenantId = first.File.TenantId, FileName = "alias.bin", FileSize = 5, PartSize = 5 }, ct);
        await multipart.UploadPartAsync(new UploadMultipartPartRequestDto
        { UploadId = init.UploadId, PartNumber = 1, ContentLength = 5, Content = new MemoryStream("hello"u8.ToArray()) }, ct);
        await multipart.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        await new MultipartUploadBackgroundTaskProcessor(sessions, parts, files, paths,
            NullLogger<MultipartUploadBackgroundTaskProcessor>.Instance).MergePartsAsync(init.UploadId, ct);

        var status = await multipart.GetStatusAsync(init.UploadId, ct);
        var repeated = await multipart.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        Assert.Equal(first.File.StoredFileId, status!.StoredFileId);
        Assert.Equal(stored!.PhysicalPath, status.RelativePath);
        Assert.Equal(stored.PhysicalPath, repeated.RelativePath);
        Assert.EndsWith(".txt", status.RelativePath);
        var expectedPath = Path.GetFullPath(Path.Combine(paths.DataPath, stored.PhysicalPath));
        Assert.Equal(expectedPath, status.PhysicalPath);
        Assert.Equal(expectedPath, repeated.PhysicalPath);
        Assert.True(File.Exists(status.PhysicalPath));
        Assert.Equal("hello", await File.ReadAllTextAsync(repeated.PhysicalPath, ct));
        Assert.Single(await new StorageCommitRepository(factory).GetAllStoredAsync(ct));
    }

    /// <summary>
    /// Verifies that telemetry distinguishes logical payload, deduplicated content, and actual space reclaimed.
    /// </summary>
    [Fact]
    public async Task CommitMetrics_CountLogicalPayloadDeduplicationAndActualReclamation()
    {
        var service = await ServiceAsync();
        var before = StorageTransferMetrics.GetSnapshot();
        var first = await service.SaveFileAsync(Request("hello"u8.ToArray()), TestContext.Current.CancellationToken);
        var second = await service.SaveFileAsync(Request("hello"u8.ToArray()), TestContext.Current.CancellationToken);
        Assert.True(first.Success);
        Assert.True(second.Success);
        var saved = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.CommittedFiles + 2, saved.CommittedFiles);
        Assert.Equal(before.CommittedPayloadBytes + 10, saved.CommittedPayloadBytes);
        Assert.Equal(before.DeduplicatedFiles + 1, saved.DeduplicatedFiles);
        Assert.Equal(before.StagedBytes + 10, saved.StagedBytes);
        Assert.Equal(before.HashedBytes + 10, saved.HashedBytes);
        Assert.Equal(before.ActiveTemporaryFiles, saved.ActiveTemporaryFiles);
        Assert.Equal(before.ActiveTemporaryBytes, saved.ActiveTemporaryBytes);
        Assert.True(saved.CommitSeconds > before.CommitSeconds);
        await service.DeleteFileAsync(first.File!.FileGuid, TestContext.Current.CancellationToken);
        Assert.Equal(before.ReclaimedFiles, StorageTransferMetrics.GetSnapshot().ReclaimedFiles);
        await service.DeleteFileAsync(second.File!.FileGuid, TestContext.Current.CancellationToken);
        var removed = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.ReclaimedFiles + 1, removed.ReclaimedFiles);
        Assert.Equal(before.ReclaimedBytes + 5, removed.ReclaimedBytes);
    }

    /// <summary>
    /// Verifies that a failed commit releases temporary file ownership without reporting a successful payload.
    /// </summary>
    [Fact]
    public async Task FailedCommit_DoesNotCountSuccessfulPayloadAndReleasesTemporaryOwnership()
    {
        var service = await ServiceAsync();
        using (var connection = Open())
            await connection.ExecuteAsync("CREATE TRIGGER reject_commit BEFORE INSERT ON tenant_files BEGIN SELECT RAISE(ABORT,'injected failure'); END;");
        var before = StorageTransferMetrics.GetSnapshot();
        var result = await service.SaveFileAsync(Request("hello"u8.ToArray()), TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal(SaveFileStatus.StorageFailed, result.Status);
        var after = StorageTransferMetrics.GetSnapshot();
        Assert.Equal(before.FailedCommits + 1, after.FailedCommits);
        Assert.Equal(before.CommittedFiles, after.CommittedFiles);
        Assert.Equal(before.CommittedPayloadBytes, after.CommittedPayloadBytes);
        Assert.Equal(before.ActiveTemporaryFiles, after.ActiveTemporaryFiles);
        Assert.Equal(before.ActiveTemporaryBytes, after.ActiveTemporaryBytes);
    }

    /// <summary>
    /// Creates SQLite storage state and wires the service to the fixture's paths, tenant, and limiter.
    /// </summary>
    /// <returns>Storage service and related fixture state used to inspect commit results.</returns>
    private async Task<FileStorageService> ServiceAsync()
    {
        Directory.CreateDirectory(Path.Combine(_root, "data"));
        DapperTypeHandlers.Register();
        using (var connection = Open()) Assert.True(await new DbSchemaV1().ApplyAsync(connection, null, null, TestContext.Current.CancellationToken));
        var factory = new Factory(DatabasePath);
        var tenant = new Tenant { UserId = Guid.CreateVersion7(), ExternalTenantId = Guid.CreateVersion7(), Name = "Owner", IsActive = true };
        await new TenantRepository(factory).InsertAsync(tenant, TestContext.Current.CancellationToken);
        var accessor = new Accessor(new CurrentTenantContext { TenantId = tenant.Id, CanWrite = true, CanDelete = true, CanRead = true, IsAdmin = true });
        return new(new TenantFileRepository(factory), new StoredFileRepository(factory), accessor, new Authorization(accessor), new Queue(), _limiter,
            new ApplicationPaths { BasePath = _root, DataPath = Path.Combine(_root, "data"), TempPath = Path.Combine(_root, "temp"), LogsPath = Path.Combine(_root, "logs") },
            NullLogger<FileStorageService>.Instance, new StorageCommitRepository(factory));
    }
    /// <summary>
    /// Wraps fixture bytes as the content of a file save request.
    /// </summary>
    /// <param name="bytes">Payload bytes read by the storage service.</param>
    /// <returns>Save request with an in-memory content stream.</returns>
    private static SaveFileRequest Request(byte[] bytes) => new() { FileName = "file.txt", Content = new MemoryStream(bytes) };
    /// <summary>
    /// Opens a SQLite connection to the current test fixture.
    /// </summary>
    /// <returns>An open database connection that the caller must dispose.</returns>
    private SqliteConnection Open() { var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False;Foreign Keys=True"); connection.Open(); return connection; }
    /// <summary>
    /// Releases the fixture's transfer resources and removes its temporary files.
    /// </summary>
    public async ValueTask DisposeAsync() { await _limiter.DisposeAsync(); if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    /// <summary>
    /// Creates SQLite connections to the storage metrics fixture database.
    /// </summary>
    /// <param name="path">Database file path.</param>
    private sealed class Factory(string path) : IDbConnectionFactory
    {
        /// <summary>
        /// Creates a SQLite connection configured for the fixture database.
        /// </summary>
        /// <returns>An unopened connection for the caller to manage.</returns>
        public IDbConnection CreateConnection() => new SqliteConnection($"Data Source={path};Pooling=False;Foreign Keys=True");
    }
    /// <summary>
    /// Supplies the fixed tenant context used by the storage metrics tests.
    /// </summary>
    /// <param name="current">Tenant context to expose to the storage service.</param>
    private sealed class Accessor(CurrentTenantContext current) : ICurrentTenantAccessor
    {
        /// <summary>
        /// Gets or sets the identity exposed by the fixture's tenant accessor.
        /// </summary>
        public CurrentTenantContext? Current { get; set; } = current;
        /// <summary>
        /// Reads the tenant context installed by the fixture.
        /// </summary>
        /// <returns>The selected test tenant context.</returns>
        public CurrentTenantContext GetRequired() => Current!;
    }
    /// <summary>
    /// Supplies the fixture tenant without introducing additional authorization failures into storage metrics tests.
    /// </summary>
    /// <param name="accessor">Accessor holding the selected test tenant.</param>
    private sealed class Authorization(Accessor accessor) : ITenantAuthorizationService
    {
        /// <summary>
        /// Reads the tenant context set up for the storage metrics test.
        /// </summary>
        /// <returns>Current context exposed by the fixture accessor.</returns>
        public CurrentTenantContext GetRequiredCurrentTenant() => accessor.GetRequired();
        /// <summary>
        /// Treats the fixture caller as authenticated.
        /// </summary>
        public void DemandAuthenticated() { }
        /// <summary>
        /// Allows the administrative check without requiring an admin principal.
        /// </summary>
        public void DemandAdmin() { }
        /// <summary>
        /// Accepts the service's permission check without evaluating roles.
        /// </summary>
        /// <param name="permission">Requested permission, unused by this fixture.</param>
        public void DemandPermission(TenantPermission permission) { }
        /// <summary>
        /// Allows the internal tenant access check without comparing ownership.
        /// </summary>
        /// <param name="tenantId">Requested internal tenant ID, unused by this fixture.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public Task DemandAdminOrSameTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        /// <summary>
        /// Allows the public tenant access check without comparing ownership.
        /// </summary>
        /// <param name="tenantGuid">Requested public tenant ID, unused by this fixture.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public Task DemandAdminOrSameTenantGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    /// <summary>
    /// Completes background enqueue calls without starting any workers in storage metrics tests.
    /// </summary>
    private sealed class Queue : IFileStorageBackgroundTaskQueue
    {
        /// <summary>
        /// Acknowledges the request without scheduling or executing background work.
        /// </summary>
        /// <param name="task">Task requested by the caller.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public ValueTask QueueAsync(FileStorageBackgroundTask task, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public ValueTask<FileStorageBackgroundTask> DequeueAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        /// <summary>
        /// Reports no scheduled task without evaluating the supplied search criteria.
        /// </summary>
        /// <param name="type">Background task type to search for.</param>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="valueId">Optional work item ID used to narrow the match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>False for all requests in this fixture.</returns>
        public ValueTask<bool> ExistTaskAsync(FileStorageBackgroundTaskType type, Guid? tenantId, Guid? valueId, CancellationToken cancellationToken = default) => ValueTask.FromResult(false);
    }
}
