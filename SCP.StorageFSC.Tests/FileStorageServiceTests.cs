// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using scp.filestorage.Services;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.Data.Repositories;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;
using System.Security.Cryptography;
using System.Text;
using scp.filestorage.Common;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises deduplication, tenant file links, storage permissions, upload staging, and physical cleanup.
/// </summary>
public sealed class FileStorageServiceTests : IDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _dataPath = Path.Combine(Path.GetTempPath(), "scp-filestorage-tests", Guid.NewGuid().ToString("N"));
    /// <summary>
    /// Fixture repository containing the metadata for stored physical objects.
    /// </summary>
    private readonly InMemoryStoredFileRepository _storedFiles = new();
    /// <summary>
    /// Fixture repository containing the logical file links for each tenant.
    /// </summary>
    private readonly InMemoryTenantFileRepository _tenantFiles = new();
    /// <summary>
    /// Fixture identity source used to change the tenant under test.
    /// </summary>
    private readonly TestCurrentTenantAccessor _currentTenant = new();
    /// <summary>
    /// Permission-checking spy used to verify requirements on storage operations.
    /// </summary>
    private readonly TestTenantAuthorizationService _authorization = new();
    /// <summary>
    /// Queue spy used to inspect background work without a running worker.
    /// </summary>
    private readonly TestFileStorageBackgroundTaskQueue _backgroundTaskQueue = new();
    /// <summary>
    /// Transfer limiters retained so teardown can release their timers and leases.
    /// </summary>
    private readonly List<FileTransferLimiter> _limiters = [];

    /// <summary>
    /// Initializes the test storage paths and service dependencies.
    /// </summary>
    public FileStorageServiceTests()
    {
        Directory.CreateDirectory(_dataPath);
    }

    /// <summary>
    /// Verifies that repeating the same key and content keeps one reference to the stored file.
    /// </summary>
    [Fact]
    public async Task SaveFileAsync_SameExternalKeyAndContent_DoesNotInflateReferences()
    {
        var sut = CreateService();
        foreach (var attempt in Enumerable.Range(0, 3))
        {
            using var content = new MemoryStream("unchanged document"u8.ToArray());
            var result = await sut.SaveFileAsync(new SaveFileRequest
            {
                FileName = "same.txt", ExternalKey = "same-document", Content = content
            }, TestContext.Current.CancellationToken);
            Assert.True(result.Success);
        }
        Assert.Single(_tenantFiles.Items);
        Assert.Equal(1, Assert.Single(_storedFiles.Items).ReferenceCount);
    }

    /// <summary>
    /// Verifies that new content is written to physical storage and linked to the current tenant.
    /// </summary>
    [Fact]
    public async Task SaveFileAsync_StoresNewPhysicalFileAndCreatesTenantLink()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var bytes = Encoding.UTF8.GetBytes("hello from file storage");

        var result = await sut.SaveFileAsync(new SaveFileRequest
        {
            FileName = "document.txt",
            ContentType = "text/plain",
            Category = "docs",
            ExternalKey = "doc-1",
            Content = new MemoryStream(bytes)
        }, cancellationToken);

        Assert.True(result.Success);
        Assert.Equal(SaveFileStatus.Success, result.Status);
        Assert.NotNull(result.File);
        Assert.Equal(_currentTenant.Current!.TenantId, result.File.TenantId);
        Assert.Equal("document.txt", result.File.FileName);
        Assert.Equal("text/plain", result.File.ContentType);
        Assert.Equal(bytes.Length, result.File.FileSize);

        var storedFile = Assert.Single(_storedFiles.Items);
        var expectedSha256 = Convert.ToHexString(SHA256.HashData(bytes));
        Assert.Equal(expectedSha256, storedFile.Sha256);
        Assert.Equal(1, storedFile.ReferenceCount);
        Assert.True(File.Exists(Path.Combine(_dataPath, storedFile.PhysicalPath)));

        var tenantFile = Assert.Single(_tenantFiles.Items);
        Assert.Equal(storedFile.Id, tenantFile.StoredFileId);
        Assert.Equal(result.File.FileGuid, tenantFile.FileGuid);
    }

    /// <summary>
    /// Verifies that another link to existing content reuses its physical file and increments its reference count.
    /// </summary>
    [Fact]
    public async Task SaveFileAsync_WhenContentAlreadyStored_ReusesStoredFileAndIncrementsReferenceCount()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var bytes = Encoding.UTF8.GetBytes("same bytes");
        var existing = new StoredFile
        {
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            Crc32 = Convert.ToHexString(System.IO.Hashing.Crc32.Hash(bytes)),
            FileSize = bytes.Length,
            PhysicalPath = "aa/bb/existing.txt",
            OriginalFileName = "existing.txt",
            ContentType = "text/plain",
            ReferenceCount = 1,
            CreatedUtc = DateTime.UtcNow
        };
        await _storedFiles.InsertAsync(existing, cancellationToken);

        var result = await sut.SaveFileAsync(new SaveFileRequest
        {
            FileName = "copy.txt",
            Content = new MemoryStream(bytes)
        }, cancellationToken);

        Assert.True(result.Success);
        Assert.Single(_storedFiles.Items);
        Assert.Equal(2, existing.ReferenceCount);
        Assert.Single(_tenantFiles.Items);
        Assert.Equal(existing.Id, result.File!.StoredFileId);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(_dataPath, existing.PhysicalPath), cancellationToken));
        Assert.Empty(Directory.EnumerateFiles(_dataPath, ".tmp_*"));
    }

    /// <summary>
    /// Verifies that an upload without a file name returns a validation error.
    /// </summary>
    [Fact]
    public async Task SaveFileAsync_WhenFileNameIsBlank_ReturnsValidationError()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();

        var result = await sut.SaveFileAsync(new SaveFileRequest
        {
            FileName = " ",
            Content = new MemoryStream([1, 2, 3])
        }, cancellationToken);

        Assert.False(result.Success);
        Assert.Equal(SaveFileStatus.ValidationError, result.Status);
        Assert.Equal("validation.file_name_invalid", result.ErrorCode);
        Assert.Empty(_storedFiles.Items);
        Assert.Empty(_tenantFiles.Items);
    }

    /// <summary>
    /// Verifies that storage adopts an already staged upload without rereading its source or creating a second temporary copy.
    /// </summary>
    [Fact]
    public async Task SaveFileAsync_TrustedHttpArtifact_MovesWithoutAnotherReadOrTemporaryCopy()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = "verified once at the HTTP boundary"u8.ToArray();
        using var source = new ObservedReadStream(bytes);
        await using var staged = await StagedFile.CreateAsync(source, Path.Combine(_dataPath, "http-staging"), 1024, bytes.Length, ct);
        await using var opened = new FileStream(staged.TemporaryPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);

        var result = await CreateService().SaveFileAsync(new()
        {
            FileName = "verified.txt", Content = opened, IsHttpTransferControlled = true, TrustedStagedFile = staged
        }, ct);

        Assert.True(result.Success);
        Assert.Equal(bytes.Length, source.BytesRead);
        Assert.Equal(0, opened.Position);
        Assert.False(File.Exists(staged.TemporaryPath));
        Assert.False(Directory.Exists(Path.Combine(_dataPath, "temp", "staging")));
        var stored = Assert.Single(_storedFiles.Items);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(_dataPath, stored.PhysicalPath), ct));
        Assert.Equal(staged.Sha256, result.File!.Sha256);
        Assert.Equal(0, Assert.Single(_limiters).GetSnapshot().Upload.Admitted);
    }

    /// <summary>
    /// Verifies that cancellation during staging discards the partial write and leaves no committed metadata or held lease.
    /// </summary>
    [Fact]
    public async Task SaveFileAsync_CancelledDuringInitialStaging_LeavesNoRowsFilesOrLease()
    {
        var ct = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var source = new ObservedReadStream(new byte[4096], cancellation.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateService().SaveFileAsync(new()
        {
            FileName = "cancelled.bin", Content = source
        }, cancellation.Token));
        Assert.Empty(_storedFiles.Items);
        Assert.Empty(_tenantFiles.Items);
        Assert.Empty(Directory.GetFiles(_dataPath, "*", SearchOption.AllDirectories));
        var metrics = Assert.Single(_limiters).GetSnapshot().Upload;
        Assert.Equal(0, metrics.ActiveTransfers);
        Assert.Equal(1, metrics.Cancelled);
    }

    /// <summary>
    /// Verifies that uploading the same content after deletion restores the stored identity and physical file.
    /// </summary>
    [Fact]
    public async Task SaveFileAsync_ReuploadAfterDeletion_RevivesIdentityAndRepairsPhysicalFile()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var bytes = "restorable content"u8.ToArray();
        var first = await service.SaveFileAsync(new() { FileName = "first.txt", Content = new MemoryStream(bytes) }, ct);
        var storedId = first.File!.StoredFileId;
        Assert.True(await service.DeleteFileAsync(first.File.FileGuid, ct));
        Assert.True(Assert.Single(_storedFiles.Items).IsDeleted);
        var second = await service.SaveFileAsync(new() { FileName = "second.txt", Content = new MemoryStream(bytes) }, ct);
        Assert.True(second.Success);
        Assert.Equal(storedId, second.File!.StoredFileId);
        var stored = Assert.Single(_storedFiles.Items);
        Assert.False(stored.IsDeleted);
        Assert.Equal(1, stored.ReferenceCount);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(_dataPath, stored.PhysicalPath), ct));
    }

    /// <summary>
    /// Wraps test content so a test can observe or interrupt reads performed by upload staging.
    /// </summary>
    /// <param name="bytes">Bytes read from the stream.</param>
    /// <param name="afterRead">Optional callback invoked after a read.</param>
    private sealed class ObservedReadStream(byte[] bytes, Action? afterRead = null) : Stream
    {
        /// <summary>
        /// Total bytes copied from the input into reader buffers.
        /// </summary>
        public int BytesRead;
        /// <summary>
        /// Gets a value indicating that the fixture accepts read operations.
        /// </summary>
        public override bool CanRead => true;
        /// <summary>
        /// Gets a value indicating that the fixture does not support seeking.
        /// </summary>
        public override bool CanSeek => false;
        /// <summary>
        /// Gets a value indicating that the fixture does not support writing.
        /// </summary>
        public override bool CanWrite => false;
        /// <summary>
        /// Gets the unsupported length of the fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream length is requested.</exception>
        public override long Length => throw new NotSupportedException();
        /// <summary>
        /// Gets or sets the unsupported position of the nonseekable fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream position is read or changed.</exception>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        /// <summary>
        /// Copies available fixture bytes into the buffer and invokes the read hook after a nonempty read.
        /// </summary>
        /// <param name="buffer">Destination buffer for the bytes read.</param>
        /// <param name="cancellationToken">Token checked before or during the read.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(buffer.Length, bytes.Length - BytesRead);
            bytes.AsMemory(BytesRead, count).CopyTo(buffer);
            BytesRead += count;
            if (count > 0) afterRead?.Invoke();
            return ValueTask.FromResult(count);
        }
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Flush() => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="origin">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="value">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Verifies that crossing the single-upload limit rejects the stream and removes temporary content.
    /// </summary>
    [Fact]
    public async Task SaveFileAsync_WhenStreamExceedsSingleUploadLimit_RejectsAndCleansTemporaryFile()
    {
        var sut = CreateService();
        using var content = new OversizedStream();

        var result = await sut.SaveFileAsync(new SaveFileRequest
        {
            FileName = "too-large.bin",
            Content = content
        }, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(SaveFileStatus.ValidationError, result.Status);
        Assert.Empty(_storedFiles.Items);
        Assert.Empty(_tenantFiles.Items);
        Assert.Empty(Directory.EnumerateFiles(_dataPath, ".tmp_*"));
        Assert.True(content.BytesRead <= 129L * 1024 * 1024);
    }

    /// <summary>
    /// Verifies that download rejects a stored path outside the configured root.
    /// </summary>
    /// <param name="path">Stored path used to exercise traversal or root escape.</param>
    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("..\\outside.txt")]
    public async Task OpenReadAsync_WhenStoredPathEscapesRoot_RejectsPath(string path)
    {
        var tenantFile = await InsertTenantFileAsync(false, TestContext.Current.CancellationToken);
        var storedFile = Assert.Single(_storedFiles.Items);
        storedFile.PhysicalPath = path;

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateService().OpenReadAsync(
            tenantFile.FileGuid, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Generates content beyond the upload limit without constructing a correspondingly large input buffer.
    /// </summary>
    private sealed class OversizedStream : Stream
    {
        /// <summary>
        /// Length of the generated stream in bytes, large enough to cross the single-upload limit.
        /// </summary>
        private const long LengthToSend = 129L * 1024 * 1024;
        /// <summary>
        /// Gets the number of bytes the oversized source has produced so far.
        /// </summary>
        public long BytesRead { get; private set; }
        /// <summary>
        /// Gets a value indicating that the fixture accepts read operations.
        /// </summary>
        public override bool CanRead => true;
        /// <summary>
        /// Gets a value indicating that the fixture does not support seeking.
        /// </summary>
        public override bool CanSeek => false;
        /// <summary>
        /// Gets a value indicating that the fixture does not support writing.
        /// </summary>
        public override bool CanWrite => false;
        /// <summary>
        /// Gets the unsupported length of the fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream length is requested.</exception>
        public override long Length => throw new NotSupportedException();
        /// <summary>
        /// Gets the number of bytes already produced by this nonseekable stream.
        /// </summary>
        /// <exception cref="NotSupportedException">When the caller attempts to reposition the stream.</exception>
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        /// <summary>
        /// Produces zero-filled bytes from the synthetic stream without allocating all its content.
        /// </summary>
        /// <param name="buffer">Destination array for generated bytes.</param>
        /// <param name="offset">First byte position in the caller's buffer.</param>
        /// <param name="count">Requested read size in bytes.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, LengthToSend - BytesRead);
            buffer.AsSpan(offset, read).Clear();
            BytesRead += read;
            return read;
        }
        /// <summary>
        /// Produces zero-filled bytes from the synthetic stream after checking cancellation.
        /// </summary>
        /// <param name="buffer">Destination buffer for the bytes read.</param>
        /// <param name="cancellationToken">Token checked before or during the read.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = (int)Math.Min(buffer.Length, LengthToSend - BytesRead);
            buffer.Span[..read].Clear();
            BytesRead += read;
            return ValueTask.FromResult(read);
        }
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Flush() => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="origin">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="value">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Verifies that a stored file linked to the current tenant can be opened and read.
    /// </summary>
    [Fact]
    public async Task OpenReadAsync_WhenFileBelongsToCurrentTenant_ReturnsReadableContent()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var saveResult = await sut.SaveFileAsync(new SaveFileRequest
        {
            FileName = "open.txt",
            Content = new MemoryStream(Encoding.UTF8.GetBytes("read me"))
        }, cancellationToken);

        await using var opened = await sut.OpenReadAsync(saveResult.File!.FileGuid, cancellationToken);

        Assert.NotNull(opened);
        using var reader = new StreamReader(opened!.Content, Encoding.UTF8);
        Assert.Equal("read me", await reader.ReadToEndAsync(cancellationToken));
    }

    /// <summary>
    /// Verifies that deleting the last reference removes file content but retains the stored identity as a tombstone.
    /// </summary>
    [Fact]
    public async Task DeleteFileAsync_WhenLastReference_RemovesPhysicalFileAndRetainsTombstone()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var saveResult = await sut.SaveFileAsync(new SaveFileRequest
        {
            FileName = "delete.txt",
            Content = new MemoryStream(Encoding.UTF8.GetBytes("delete me"))
        }, cancellationToken);
        var storedFile = Assert.Single(_storedFiles.Items);
        var fullPath = Path.Combine(_dataPath, storedFile.PhysicalPath);

        var deleted = await sut.DeleteFileAsync(saveResult.File!.FileGuid, cancellationToken);

        Assert.True(deleted);
        Assert.True(Assert.Single(_storedFiles.Items).IsDeleted);
        Assert.Equal(0, storedFile.ReferenceCount);
        Assert.False(File.Exists(fullPath));
        Assert.True(Assert.Single(_tenantFiles.Items).DeletedUtc.HasValue);
    }

    /// <summary>
    /// Verifies that listing exposes only valid tenant links to available stored files.
    /// </summary>
    [Fact]
    public async Task GetFilesAsync_FiltersDeletedOrMissingStoredFiles()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var visible = await InsertTenantFileAsync(storedFileDeleted: false, cancellationToken);
        await InsertTenantFileAsync(storedFileDeleted: true, cancellationToken);
        _tenantFiles.Add(new TenantFile
        {
            Id = Guid.NewGuid(),
            TenantId = _currentTenant.Current!.TenantId!.Value,
            StoredFileId = Guid.NewGuid(),
            FileGuid = Guid.NewGuid(),
            FileName = "missing.txt",
            IsActive = true,
            CreatedUtc = DateTime.UtcNow
        });

        var files = await sut.GetFilesAsync(cancellationToken);

        var file = Assert.Single(files);
        Assert.Equal(visible.FileGuid, file.FileGuid);
    }

    /// <summary>
    /// Verifies that the service operations request the tenant permissions appropriate for their action.
    /// </summary>
    [Fact]
    public async Task ServiceMethods_DemandExpectedTenantPermissions()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();

        await sut.SaveFileAsync(new SaveFileRequest
        {
            FileName = "permissions.txt",
            Content = new MemoryStream(Encoding.UTF8.GetBytes("permissions"))
        }, cancellationToken);
        await sut.GetFilesAsync(cancellationToken);
        await sut.DeleteFileAsync(Guid.NewGuid(), cancellationToken);

        Assert.Contains(TenantPermission.Write, _authorization.DemandedPermissions);
        Assert.Contains(TenantPermission.Read, _authorization.DemandedPermissions);
        Assert.Contains(TenantPermission.Delete, _authorization.DemandedPermissions);
    }

    /// <summary>
    /// Verifies that a nonadministrator cannot issue the orphan file cleanup operation.
    /// </summary>
    [Fact]
    public async Task DeleteOrphanFilesAsync_WhenCurrentTokenIsNotAdmin_ThrowsUnauthorizedAccessException()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        _currentTenant.Current!.IsAdmin = false;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sut.DeleteOrphanFilesAsync(cancellationToken));
    }

    /// <summary>
    /// Releases the fixture's transfer resources and removes its temporary files.
    /// </summary>
    public void Dispose()
    {
        foreach (var limiter in _limiters) limiter.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (Directory.Exists(_dataPath))
        {
            Directory.Delete(_dataPath, recursive: true);
        }
    }

    /// <summary>
    /// Constructs the storage service with fixture repositories, authorization, and background queue.
    /// </summary>
    /// <returns>Storage service configured to operate on this test's directory.</returns>
    private FileStorageService CreateService()
    {
        return new FileStorageService(
            _tenantFiles,
            _storedFiles,
            _currentTenant,
            _authorization,
            _backgroundTaskQueue,
            CreateTransferLimiter(),
            new ApplicationPaths()
            {
                BasePath = _dataPath,
                DataPath = _dataPath,
                LogsPath = Path.Combine(_dataPath, "logs"),
                TempPath = Path.Combine(_dataPath, "temp")
            },
            NullLogger<FileStorageService>.Instance,
            new InMemoryStorageCommitRepository(_storedFiles, _tenantFiles));
    }

    /// <summary>
    /// Creates a limiter with fixture bandwidth and concurrency and retains it for teardown.
    /// </summary>
    /// <returns>Limiter to use for the test service.</returns>
    private FileTransferLimiter CreateTransferLimiter()
    {
        var limiter = new FileTransferLimiter(
            maxConcurrentUploads: 4,
            maxConcurrentDownloads: 20,
            uploadBytesPerSecond: 50L * 1024 * 1024,
            downloadBytesPerSecond: 100L * 1024 * 1024);
        _limiters.Add(limiter);
        return limiter;
    }

    // This fake implements the repository contract for service-boundary tests. SQLite
    // transaction, FK, compare/update and concurrent-commit behavior are verified separately.
    /// <summary>
    /// Maintains stored objects and tenant file links in memory for service-level storage commit tests.
    /// </summary>
    /// <param name="storedFiles">Repository holding stored content records.</param>
    /// <param name="tenantFiles">Repository holding tenant file links.</param>
    private sealed class InMemoryStorageCommitRepository(InMemoryStoredFileRepository storedFiles, InMemoryTenantFileRepository tenantFiles) : IStorageCommitRepository
    {
        /// <summary>
        /// Looks up previously recorded stored metadata by SHA-256 fingerprint.
        /// </summary>
        /// <param name="sha256">SHA-256 fingerprint to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>First matching record, or null when no stored content matches.</returns>
        public Task<StoredFile?> FindBySha256Async(string sha256, CancellationToken cancellationToken = default) =>
            Task.FromResult(storedFiles.Items.FirstOrDefault(file => file.Sha256 == sha256));

        /// <summary>
        /// Reuses or inserts physical file metadata and applies the optional tenant link under the fixture lock.
        /// </summary>
        /// <param name="candidate">Candidate object metadata offered to the commit.</param>
        /// <param name="link">Optional tenant file link associated with the candidate object.</param>
        /// <param name="multipartUploadId">Upload session identifier supplied by the caller and unused by the fixture.</param>
        /// <param name="cancellationToken">Token checked before entering the commit.</param>
        /// <returns>Stored object, committed link when supplied, and whether the content already existed.</returns>
        public Task<StorageCommitResult> CommitAsync(StoredFile candidate, TenantFile? link, Guid? multipartUploadId, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (storedFiles)
            {
                var stored = storedFiles.Items.FirstOrDefault(file => file.Sha256 == candidate.Sha256);
                var duplicate = stored is not null;
                if (stored is null)
                {
                    stored = candidate;
                    storedFiles.InsertAsync(stored, cancellationToken).GetAwaiter().GetResult();
                }
                stored.IsDeleted = false;
                stored.DeletedUtc = null;
                if (link is null) return Task.FromResult(new StorageCommitResult(stored, null, duplicate));
                var previous = tenantFiles.Items.FirstOrDefault(file => file.IsActive && file.TenantId == link.TenantId &&
                    (file.FileGuid == link.FileGuid || !string.IsNullOrWhiteSpace(link.ExternalKey) && file.ExternalKey == link.ExternalKey));
                if (previous is null)
                {
                    link.StoredFileId = stored.Id;
                    tenantFiles.InsertAsync(link, cancellationToken).GetAwaiter().GetResult();
                    stored.ReferenceCount++;
                }
                else
                {
                    if (previous.StoredFileId != stored.Id)
                    {
                        var old = storedFiles.Items.Single(file => file.Id == previous.StoredFileId);
                        old.ReferenceCount = Math.Max(0, old.ReferenceCount - 1);
                        stored.ReferenceCount++;
                    }
                    previous.StoredFileId = stored.Id;
                    previous.FileName = link.FileName;
                    previous.Category = link.Category;
                    link = previous;
                }
                return Task.FromResult(new StorageCommitResult(stored, link, duplicate));
            }
        }

        /// <summary>
        /// Deactivates the matching fixture file link and updates the stored object's reference count.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="fileGuid">Public file ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Associated stored object when present, or null when the fixture cannot resolve the link or object.</returns>
        public Task<StoredFile?> DeleteTenantFileAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            lock (storedFiles)
            {
                var link = tenantFiles.Items.FirstOrDefault(file => file.TenantId == tenantId && file.FileGuid == fileGuid && file.IsActive);
                if (link is null) return Task.FromResult<StoredFile?>(null);
                link.IsActive = false;
                link.DeletedUtc = DateTime.UtcNow;
                var stored = storedFiles.Items.Single(file => file.Id == link.StoredFileId);
                stored.ReferenceCount = Math.Max(0, stored.ReferenceCount - 1);
                return Task.FromResult<StoredFile?>(stored);
            }
        }

        /// <summary>
        /// Marks the stored object deleted when its recorded reference count is zero.
        /// </summary>
        /// <param name="storedId">Internal ID of the stored physical object.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Marked object, or null if the object does not exist or still has references.</returns>
        public Task<StoredFile?> MarkOrphanDeletedAsync(Guid storedId, CancellationToken cancellationToken = default)
        {
            var stored = storedFiles.Items.FirstOrDefault(file => file.Id == storedId && file.ReferenceCount == 0);
            if (stored is not null) { stored.IsDeleted = true; stored.DeletedUtc = DateTime.UtcNow; }
            return Task.FromResult(stored);
        }
        /// <summary>
        /// Exposes the stored-content collection for inspection by the storage service.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Current fixture metadata collection, including deleted entries.</returns>
        public Task<IReadOnlyList<StoredFile>> GetAllStoredAsync(CancellationToken cancellationToken = default) => Task.FromResult(storedFiles.Items);
    }

    /// <summary>
    /// Captures requests to process file storage work without running a hosted background worker.
    /// </summary>
    private sealed class TestFileStorageBackgroundTaskQueue : IFileStorageBackgroundTaskQueue
    {
        /// <summary>
        /// Acknowledges the request without scheduling or executing background work.
        /// </summary>
        /// <param name="task">Task requested by the caller.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public ValueTask QueueAsync(FileStorageBackgroundTask task, CancellationToken cancellationToken = default)
        {
            return ValueTask.CompletedTask;
        }

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public ValueTask<FileStorageBackgroundTask> DequeueAsync(CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Reports no scheduled task without evaluating the supplied search criteria.
        /// </summary>
        /// <param name="type">Background task type to search for.</param>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="valueId">Optional work item ID used to narrow the match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>False for all requests in this fixture.</returns>
        public ValueTask<bool> ExistTaskAsync(
            FileStorageBackgroundTaskType type,
            Guid? tenantId,
            Guid? valueId,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(false);
        }
    }

    /// <summary>
    /// Seeds stored-content metadata and a corresponding logical file link for the current tenant.
    /// </summary>
    /// <param name="storedFileDeleted">Whether the referenced stored file is marked deleted.</param>
    /// <param name="cancellationToken">Token forwarded to the repository operations.</param>
    /// <returns>Seeded tenant file link used by downstream assertions.</returns>
    private async Task<TenantFile> InsertTenantFileAsync(
        bool storedFileDeleted,
        CancellationToken cancellationToken)
    {
        var storedFile = new StoredFile
        {
            Sha256 = Guid.NewGuid().ToString("N"),
            Crc32 = Guid.NewGuid().ToString("N")[..8],
            FileSize = 10,
            PhysicalPath = Guid.NewGuid().ToString("N"),
            OriginalFileName = "file.txt",
            ReferenceCount = 1,
            IsDeleted = storedFileDeleted,
            CreatedUtc = DateTime.UtcNow
        };
        await _storedFiles.InsertAsync(storedFile, cancellationToken);

        var tenantFile = new TenantFile
        {
            TenantId = _currentTenant.Current!.TenantId!.Value,
            StoredFileId = storedFile.Id,
            FileGuid = Guid.NewGuid(),
            FileName = "file.txt",
            IsActive = true,
            CreatedUtc = DateTime.UtcNow
        };
        await _tenantFiles.InsertAsync(tenantFile, cancellationToken);

        return tenantFile;
    }

    /// <summary>
    /// Lets the tests set the current tenant directly to exercise access checks under different identities.
    /// </summary>
    private sealed class TestCurrentTenantAccessor : ICurrentTenantAccessor
    {
        /// <summary>
        /// Gets or sets the identity exposed by the fixture's tenant accessor.
        /// </summary>
        public CurrentTenantContext? Current { get; set; } = new()
        {
            TenantId = Guid.NewGuid(),
            TenantGuid = Guid.NewGuid(),
            TenantName = "Test tenant",
            TokenId = Guid.NewGuid(),
            TokenName = "Tests",
            CanRead = true,
            CanWrite = true,
            CanDelete = true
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
    /// Uses the selected test tenant to check requested permissions and expose those checks to assertions.
    /// </summary>
    private sealed class TestTenantAuthorizationService : ITenantAuthorizationService
    {
        /// <summary>
        /// Gets the list of permissions requested by the storage service.
        /// </summary>
        public List<TenantPermission> DemandedPermissions { get; } = [];

        /// <summary>
        /// Supplies a default context for storage tests that observe permission requests.
        /// </summary>
        /// <returns>A newly constructed tenant context with default values.</returns>
        public CurrentTenantContext GetRequiredCurrentTenant()
        {
            return new CurrentTenantContext();
        }

        /// <summary>
        /// Treats the fixture caller as authenticated.
        /// </summary>
        public void DemandAuthenticated()
        {
        }

        /// <summary>
        /// Allows the administrative check without requiring an admin principal.
        /// </summary>
        public void DemandAdmin()
        {
        }

        /// <summary>
        /// Records the permission demanded by the storage operation for later assertions.
        /// </summary>
        /// <param name="permission">Permission the caller requests.</param>
        public void DemandPermission(TenantPermission permission)
        {
            DemandedPermissions.Add(permission);
        }

        /// <summary>
        /// Allows the internal tenant access check without comparing ownership.
        /// </summary>
        /// <param name="tenantId">Requested internal tenant ID, unused by this fixture.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public Task DemandAdminOrSameTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        /// <summary>
        /// Allows the public tenant access check without comparing ownership.
        /// </summary>
        /// <param name="tenantGuid">Requested public tenant ID, unused by this fixture.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public Task DemandAdminOrSameTenantGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Keeps stored-file metadata in memory for tests of content lookup, references, and cleanup.
    /// </summary>
    private sealed class InMemoryStoredFileRepository : IStoredFileRepository
    {
        /// <summary>
        /// Fixture collection of physical object metadata.
        /// </summary>
        private readonly List<StoredFile> _items = [];
        /// <summary>
        /// Gets the fixture's current physical object metadata for test assertions.
        /// </summary>
        public IReadOnlyList<StoredFile> Items => _items;

        /// <summary>
        /// Appends a stored file to the in-memory fixture.
        /// </summary>
        /// <param name="file">Stored physical file metadata.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The internal ID of the supplied record.</returns>
        public Task<Guid> InsertAsync(StoredFile file, CancellationToken cancellationToken = default)
        {
            _items.Add(file);
            return Task.FromResult(file.Id);
        }

        /// <summary>
        /// Looks up a fixture stored file by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<StoredFile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.Id == id));
        }

        /// <summary>
        /// Looks up a fixture stored file by SHA-256 fingerprint.
        /// </summary>
        /// <param name="sha256">SHA-256 fingerprint to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<StoredFile?> GetBySha256Async(string sha256, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.Sha256 == sha256 && !file.IsDeleted));
        }

        /// <summary>
        /// Looks up a fixture stored file by SHA-256 and CRC-32 fingerprints.
        /// </summary>
        /// <param name="sha256">SHA-256 fingerprint to match.</param>
        /// <param name="crc32">CRC-32 fingerprint to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<StoredFile?> GetByHashesAsync(string sha256, string crc32, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.Sha256 == sha256 && file.Crc32 == crc32 && !file.IsDeleted));
        }

        /// <summary>
        /// Lists the stored file records that remain active.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<StoredFile>> GetActiveAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<StoredFile>>(
                _items.Where(file => !file.IsDeleted).ToList());
        }

        /// <summary>
        /// Adds one reference to the matching fixture object.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the stored object exists and its count was incremented, otherwise false.</returns>
        public Task<bool> IncrementReferenceCountAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var item = _items.FirstOrDefault(file => file.Id == id);
            if (item is null)
                return Task.FromResult(false);

            item.ReferenceCount++;
            return Task.FromResult(true);
        }

        /// <summary>
        /// Decrements the matching fixture object's reference count by one.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if a matching object was updated, otherwise false.</returns>
        public Task<bool> DecrementReferenceCountAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return DecrementReferenceCountAsync(id, 1, cancellationToken);
        }

        /// <summary>
        /// Subtracts references from the matching fixture object, clamping the count at zero.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="amount">Number of references to subtract.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if a matching object was updated, otherwise false.</returns>
        public Task<bool> DecrementReferenceCountAsync(Guid id, int amount, CancellationToken cancellationToken = default)
        {
            var item = _items.FirstOrDefault(file => file.Id == id);
            if (item is null)
                return Task.FromResult(false);

            item.ReferenceCount = Math.Max(0, item.ReferenceCount - amount);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Lists fixture files that still have metadata but no positive reference count.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of undeleted files with a reference count of zero or less.</returns>
        public Task<IReadOnlyList<StoredFile>> GetOrphanFilesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<StoredFile>>(_items.Where(file => file.ReferenceCount <= 0 && !file.IsDeleted).ToList());
        }

        /// <summary>
        /// Marks the fixture object deleted and records its tombstone time.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="deletedUtc">UTC time supplied for the deletion.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the fixture contained the requested object, otherwise false.</returns>
        public Task<bool> MarkDeletedAsync(Guid id, DateTime deletedUtc, CancellationToken cancellationToken = default)
        {
            var item = _items.FirstOrDefault(file => file.Id == id);
            if (item is null)
                return Task.FromResult(false);

            item.IsDeleted = true;
            item.DeletedUtc = deletedUtc;
            return Task.FromResult(true);
        }

        /// <summary>
        /// Removes matching stored file records from the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one row was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(file => file.Id == id) > 0);
        }
    }

    /// <summary>
    /// Keeps logical tenant file links in memory for listing and reference-count assertions.
    /// </summary>
    private sealed class InMemoryTenantFileRepository : ITenantFileRepository
    {
        /// <summary>
        /// Fixture collection of logical tenant file links.
        /// </summary>
        private readonly List<TenantFile> _items = [];
        /// <summary>
        /// Gets the fixture's current logical tenant file links for test assertions.
        /// </summary>
        public IReadOnlyList<TenantFile> Items => _items;

        /// <summary>
        /// Seeds a logical file link directly in the fixture repository.
        /// </summary>
        /// <param name="tenantFile">Tenant file record to retain.</param>
        public void Add(TenantFile tenantFile)
        {
            _items.Add(tenantFile);
        }

        /// <summary>
        /// Appends a tenant file link to the in-memory fixture.
        /// </summary>
        /// <param name="tenantFile">Logical tenant file link.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The internal ID of the supplied record.</returns>
        public Task<Guid> InsertAsync(TenantFile tenantFile, CancellationToken cancellationToken = default)
        {
            _items.Add(tenantFile);
            return Task.FromResult(tenantFile.Id);
        }

        /// <summary>
        /// Replaces an existing tenant file link in the fixture.
        /// </summary>
        /// <param name="tenantFile">Logical tenant file link.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the existing record was replaced, or false if its ID is absent.</returns>
        public Task<bool> UpdateAsync(TenantFile tenantFile, CancellationToken cancellationToken = default)
        {
            var index = _items.FindIndex(file => file.Id == tenantFile.Id);
            if (index < 0)
                return Task.FromResult(false);

            _items[index] = tenantFile;
            return Task.FromResult(true);
        }

        /// <summary>
        /// Looks up a fixture tenant file link by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.Id == id));
        }

        /// <summary>
        /// Looks up a fixture tenant file link by public file ID among active rows.
        /// </summary>
        /// <param name="fileGuid">Public file ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByFileGuidAsync(Guid fileGuid, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.FileGuid == fileGuid && file.IsActive));
        }

        /// <summary>
        /// Looks up a fixture tenant file link by tenant ID and external key among active rows.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="externalKey">External key identifying a logical file.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByExternalKeyAsync(Guid tenantId, string externalKey, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(
                _items.FirstOrDefault(file => file.TenantId == tenantId && file.ExternalKey == externalKey && file.IsActive));
        }

        /// <summary>
        /// Looks up a fixture tenant file link by tenant ID and public file ID among active rows.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="fileGuid">Public file ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByTenantAndFileGuidAsync(Guid tenantId, Guid fileGuid, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.TenantId == tenantId && file.FileGuid == fileGuid && file.IsActive));
        }

        /// <summary>
        /// Looks up a fixture tenant file link by file name among active rows.
        /// </summary>
        /// <param name="name">Name to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.FileName == name && file.IsActive));
        }

        /// <summary>
        /// Lists the tenant file link records for the selected tenant, limited to active rows.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<TenantFile>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<TenantFile>>(_items.Where(file => file.TenantId == tenantId && file.IsActive).ToList());
        }

        /// <summary>
        /// Lists the tenant file link records referencing the given physical object, limited to active rows.
        /// </summary>
        /// <param name="storedFileId">Stored file ID written to the session, or null to clear it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<TenantFile>> GetByStoredFileIdAsync(Guid storedFileId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<TenantFile>>(_items.Where(file => file.StoredFileId == storedFileId && file.IsActive).ToList());
        }

        /// <summary>
        /// Deactivates the matching fixture link and records its deletion time.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="deletedUtc">UTC time supplied for the deletion.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the file link was found, otherwise false.</returns>
        public Task<bool> SoftDeleteAsync(Guid id, DateTime deletedUtc, CancellationToken cancellationToken = default)
        {
            var item = _items.FirstOrDefault(file => file.Id == id);
            if (item is null)
                return Task.FromResult(false);

            item.IsActive = false;
            item.DeletedUtc = deletedUtc;
            return Task.FromResult(true);
        }

        /// <summary>
        /// Removes matching tenant file link records from the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one row was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(file => file.Id == id) > 0);
        }

        /// <summary>
        /// Looks up a fixture tenant file link by tenant ID and external key among active rows.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="externalKey">External key identifying a logical file.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<TenantFile?> GetByTenantAndExternalKeyAsync(Guid tenantId, string externalKey, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.TenantId == tenantId && file.ExternalKey == externalKey && file.IsActive));
        }

        /// <summary>
        /// Lists the tenant file link records for any requested tenant, limited to active rows.
        /// </summary>
        /// <param name="tenantIds">Internal IDs of the tenants whose links are requested.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<TenantFile>> GetByTenantIdsAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<TenantFile>>(
                _items.Where(file => tenantIds.Contains(file.TenantId) && file.IsActive).ToList());
        }
    }
}
