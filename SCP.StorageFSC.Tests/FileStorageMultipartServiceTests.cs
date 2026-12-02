using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using scp.filestorage.Controllers;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.InterfacesService;
using Microsoft.Extensions.Options;
using scp.filestorage.Data.Dto;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using scp.filestorage.Services;
using SCP.StorageFSC;
using SCP.StorageFSC.Services;
using System.Security.Cryptography;
using System.Text;
using scp.filestorage.Common;
using SCP.StorageFSC.Data.Dto;

namespace SCP.StorageFSC.Tests;

public sealed class FileStorageMultipartServiceTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "scp-multipart-tests", Guid.NewGuid().ToString("N"));
    private readonly InMemoryMultipartUploadSessionRepository _sessions = new();
    private readonly InMemoryMultipartUploadPartRepository _parts = new();
    private readonly InMemoryStoredFileRepository _storedFiles = new();
    private readonly TestFileStorageBackgroundTaskQueue _queue = new();
    private readonly Guid _tenantId = Guid.NewGuid();

    private readonly TestCurrentTenantAccessor _currentTenant = new();
    private readonly List<FileTransferLimiter> _limiters = [];
    private Exception? _nextMultipartCommitFailure;

    public FileStorageMultipartServiceTests()
    {
        _currentTenant.Current.TenantId = _tenantId;
        Directory.CreateDirectory(_rootPath);
    }

    [Fact]
    public async Task InitAsync_CreatesSessionWithExpectedPartCount()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();

        var result = await sut.InitAsync(new InitMultipartUploadRequestDto
        {
            TenantId = _tenantId,
            FileName = "video.mp4",
            FileSize = 5,
            PartSize = 2,
            ContentType = "video/mp4"
        }, cancellationToken);

        Assert.NotEqual(Guid.Empty, result.UploadId);
        Assert.Equal(_tenantId, result.TenantId);
        Assert.Equal("video.mp4", result.FileName);
        Assert.Equal(5, result.FileSize);
        Assert.Equal(2, result.PartSize);
        Assert.Equal(3, result.TotalParts);
        Assert.Equal(MultipartUploadStatus.Created, result.Status);

        var session = Assert.Single(_sessions.Items);
        Assert.Equal(result.UploadId, session.UploadId);
        Assert.True(Directory.Exists(Path.Combine(_rootPath, session.TempStoragePrefix)));
    }

    [Fact]
    public async Task UploadPartAsync_WritesPartAndMovesSessionToUploading()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: cancellationToken);
        var bytes = Encoding.UTF8.GetBytes("he");

        var result = await sut.UploadPartAsync(new UploadMultipartPartRequestDto
        {
            UploadId = init.UploadId,
            PartNumber = 1,
            Content = new MemoryStream(bytes),
            ContentLength = bytes.Length,
            PartChecksumSha256 = Sha256(bytes)
        }, cancellationToken);

        Assert.Equal(init.UploadId, result.UploadId);
        Assert.Equal(1, result.PartNumber);
        Assert.Equal(0, result.OffsetBytes);
        Assert.Equal(bytes.Length, result.SizeInBytes);
        Assert.Equal(MultipartUploadPartStatus.Uploaded, result.Status);
        Assert.Equal(Sha256(bytes), result.ChecksumSha256);

        var part = Assert.Single(_parts.Items);
        Assert.True(File.Exists(Path.Combine(_rootPath, part.StorageKey.Replace('/', Path.DirectorySeparatorChar))));
        Assert.Equal(MultipartUploadStatus.Uploading, Assert.Single(_sessions.Items).Status);
    }

    [Fact]
    public async Task UploadPartAsync_TrustedHttpArtifact_MovesWithoutReadingStagedInputAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var init = await InitAsync(service, cancellationToken: ct);
        using var source = new MemoryStream("he"u8.ToArray());
        await using var staged = await StagedFile.CreateAsync(source, Path.Combine(_rootPath, "http-staging"), 2, 2, ct);
        await using var input = new FileStream(staged.TemporaryPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);

        var result = await service.UploadPartAsync(new()
        {
            UploadId = init.UploadId, PartNumber = 1, ContentLength = 2, Content = input,
            TrustedStagedFile = staged, IsHttpTransferControlled = true
        }, ct);

        Assert.Equal(0, input.Position);
        Assert.False(File.Exists(staged.TemporaryPath));
        Assert.Equal(staged.Sha256, result.ChecksumSha256);
        Assert.Equal("he", await File.ReadAllTextAsync(Assert.Single(_parts.Items).StorageKey, ct));
        Assert.Empty(Directory.GetFiles(_rootPath, "*.stage", SearchOption.AllDirectories));
        Assert.Equal(0, Assert.Single(_limiters).GetSnapshot().Upload.Admitted);
    }

    [Fact]
    public async Task CompleteAsync_WhenAllPartsUploaded_QueuesBackgroundMerge()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var content = Encoding.UTF8.GetBytes("hello");
        var init = await InitAsync(sut, expectedChecksum: Sha256(content), cancellationToken);

        await UploadPartAsync(sut, init.UploadId, 1, "he", cancellationToken);
        await UploadPartAsync(sut, init.UploadId, 2, "ll", cancellationToken);
        await UploadPartAsync(sut, init.UploadId, 3, "o", cancellationToken);

        var result = await sut.CompleteAsync(new CompleteMultipartUploadRequestDto
        {
            UploadId = init.UploadId
        }, cancellationToken);

        Assert.Equal(MultipartUploadStatus.Completing, result.Status);
        Assert.Null(result.FinalChecksumSha256);
        var queuedTask = Assert.Single(_queue.Items);
        Assert.Equal(FileStorageBackgroundTaskType.MergeMultipartUpload, queuedTask.Type);
        Assert.Equal(_tenantId, queuedTask.TenantId);
        Assert.Equal(init.UploadId, queuedTask.ValueId);
        Assert.Equal($"Merge multipart upload {init.UploadId}", queuedTask.Descr);

        var session = Assert.Single(_sessions.Items);
        Assert.Equal(MultipartUploadStatus.Completing, session.Status);
    }

    [Fact]
    public async Task MultipartBackgroundProcessor_MergesFileAndCleansTempParts()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var processor = CreateProcessor();
        var content = Encoding.UTF8.GetBytes("hello");
        var init = await InitAsync(sut, expectedChecksum: Sha256(content), cancellationToken);

        await UploadPartAsync(sut, init.UploadId, 1, "he", cancellationToken);
        await UploadPartAsync(sut, init.UploadId, 2, "ll", cancellationToken);
        await UploadPartAsync(sut, init.UploadId, 3, "o", cancellationToken);
        await sut.CompleteAsync(new CompleteMultipartUploadRequestDto
        {
            UploadId = init.UploadId
        }, cancellationToken);

        await processor.MergePartsAsync(init.UploadId, cancellationToken);

        var session = Assert.Single(_sessions.Items);
        Assert.Equal(MultipartUploadStatus.Completed, session.Status);
        Assert.Equal(Sha256(content), session.FinalChecksumSha256);
        Assert.Empty(_parts.Items);

        var status = await sut.GetStatusAsync(init.UploadId, cancellationToken);
        Assert.NotNull(status);
        Assert.Equal(MultipartUploadStatus.Completed, status.Status);
        Assert.Equal(Sha256(content), status.FinalChecksumSha256);
        Assert.True(File.Exists(status.PhysicalPath));
        Assert.Equal("hello", await File.ReadAllTextAsync(status.PhysicalPath, cancellationToken));
        Assert.False(Directory.Exists(Path.Combine(_rootPath, session.TempStoragePrefix)));
    }

    [Fact]
    public async Task AbortAsync_RemovesUploadedPartsAndMarksSessionAborted()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: cancellationToken);
        await UploadPartAsync(sut, init.UploadId, 1, "he", cancellationToken);
        var session = Assert.Single(_sessions.Items);
        Assert.True(Directory.Exists(Path.Combine(_rootPath, session.TempStoragePrefix)));

        var result = await sut.AbortAsync(init.UploadId, cancellationToken);

        Assert.Equal(init.UploadId, result.UploadId);
        Assert.Equal(MultipartUploadStatus.Aborted, result.Status);
        Assert.Empty(_parts.Items);
        Assert.Equal(MultipartUploadStatus.Aborted, session.Status);
        Assert.False(Directory.Exists(Path.Combine(_rootPath, session.TempStoragePrefix)));
    }

    [Theory]
    [InlineData("init")]
    [InlineData("part")]
    [InlineData("status")]
    [InlineData("complete")]
    [InlineData("abort")]
    public async Task MultipartOperations_RejectAnotherTenant(string operation)
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        _currentTenant.Current.TenantId = Guid.NewGuid();

        await Assert.ThrowsAsync<TenantAccessDeniedException>(async () =>
        {
            switch (operation)
            {
                case "init": await InitAsync(sut, cancellationToken: ct); break;
                case "part": await UploadPartAsync(sut, init.UploadId, 1, "he", ct); break;
                case "status": await sut.GetStatusAsync(init.UploadId, ct); break;
                case "complete": await sut.CompleteAsync(new() { UploadId = init.UploadId }, ct); break;
                case "abort": await sut.AbortAsync(init.UploadId, ct); break;
            }
        });
        Assert.Equal(MultipartUploadStatus.Created, Assert.Single(_sessions.Items).Status);
        Assert.Empty(_parts.Items);
    }

    [Fact]
    public async Task UploadPartAsync_RejectsCompletingSessionWithoutChangingPart()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        await UploadPartAsync(sut, init.UploadId, 1, "he", ct);
        Assert.Single(_sessions.Items).Status = MultipartUploadStatus.Completing;

        await Assert.ThrowsAsync<InvalidOperationException>(() => UploadPartAsync(sut, init.UploadId, 1, "xx", ct));
        Assert.Equal("he", await File.ReadAllTextAsync(Assert.Single(_parts.Items).StorageKey, ct));
    }

    [Fact]
    public async Task UploadPartAsync_FailedReplacementPreservesPreviousPart()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        await UploadPartAsync(sut, init.UploadId, 1, "he", ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.UploadPartAsync(new()
        {
            UploadId = init.UploadId, PartNumber = 1, Content = new MemoryStream("xx"u8.ToArray()),
            ContentLength = 2, PartChecksumSha256 = Sha256("he"u8.ToArray())
        }, ct));
        Assert.Equal("he", await File.ReadAllTextAsync(Assert.Single(_parts.Items).StorageKey, ct));
        Assert.Single(Directory.GetFiles(Assert.Single(_sessions.Items).TempStoragePrefix));
    }

    [Fact]
    public async Task UploadPartAsync_StopsReadingAsSoonAsDeclaredSizeIsExceeded()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        using var content = new MemoryStream(new byte[1024 * 1024]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.UploadPartAsync(new()
        {
            UploadId = init.UploadId, PartNumber = 1, Content = content, ContentLength = 2
        }, ct));
        Assert.InRange(content.Position, 3, 3);
        Assert.Empty(_parts.Items);
        Assert.Empty(Directory.GetFiles(Assert.Single(_sessions.Items).TempStoragePrefix));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipartBackgroundProcessor_RejectsChecksumMismatchBeforePublishing(bool tamperPart)
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, expectedChecksum: Sha256("other"u8.ToArray()), cancellationToken: ct);
        await UploadPartAsync(sut, init.UploadId, 1, "he", ct);
        await UploadPartAsync(sut, init.UploadId, 2, "ll", ct);
        await UploadPartAsync(sut, init.UploadId, 3, "o", ct);
        if (tamperPart)
        {
            Assert.Single(_sessions.Items).ExpectedChecksumSha256 = null;
            await File.WriteAllTextAsync(_parts.Items[0].StorageKey, "xx", ct);
        }
        await sut.CompleteAsync(new() { UploadId = init.UploadId }, ct);

        await Assert.ThrowsAsync<InvalidDataException>(() => CreateProcessor().MergePartsAsync(init.UploadId, ct));

        Assert.Equal(MultipartUploadStatus.Failed, Assert.Single(_sessions.Items).Status);
        Assert.False(Directory.Exists(Path.Combine(_rootPath, "data")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_rootPath, "temp"), "*.merged", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task MultipartBackgroundProcessor_RejectsPartLengthTamperingAndRethrows()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var init = await InitAsync(service, cancellationToken: ct);
        await UploadPartAsync(service, init.UploadId, 1, "he", ct);
        await UploadPartAsync(service, init.UploadId, 2, "ll", ct);
        await UploadPartAsync(service, init.UploadId, 3, "o", ct);
        await service.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        await File.WriteAllTextAsync(_parts.Items[0].StorageKey, "longer", ct);

        await Assert.ThrowsAsync<InvalidDataException>(() => CreateProcessor().MergePartsAsync(init.UploadId, ct));

        Assert.Equal(MultipartUploadStatus.Failed, Assert.Single(_sessions.Items).Status);
        Assert.Empty(_storedFiles.Items);
        Assert.False(Directory.Exists(Path.Combine(_rootPath, "data")));
        Assert.Empty(Directory.GetFiles(Path.Combine(_rootPath, "temp"), "*.stage", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipartBackgroundProcessor_TransientCommitFailure_CanRetryWithoutNetworkAccounting(bool permissionFailure)
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var init = await InitAsync(service, cancellationToken: ct);
        await UploadPartAsync(service, init.UploadId, 1, "he", ct);
        await UploadPartAsync(service, init.UploadId, 2, "ll", ct);
        await UploadPartAsync(service, init.UploadId, 3, "o", ct);
        await service.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        var before = Assert.Single(_limiters).GetSnapshot();
        _nextMultipartCommitFailure = permissionFailure ? new UnauthorizedAccessException("Filesystem access denied.") : new IOException("Temporary storage commit failure.");
        if (permissionFailure) await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CreateProcessor().MergePartsAsync(init.UploadId, ct));
        else await Assert.ThrowsAsync<IOException>(() => CreateProcessor().MergePartsAsync(init.UploadId, ct));
        var failed = await service.GetStatusAsync(init.UploadId, ct);
        Assert.True(failed!.CanRetryCompletion);
        Assert.Equal("complete.retryable_storage_failed", failed.ErrorCode);
        Assert.Equal(3, _parts.Items.Count);
        Assert.Empty(Directory.GetFiles(Path.Combine(_rootPath, "temp"), "*.stage", SearchOption.AllDirectories));

        var queued = await service.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        Assert.Equal(MultipartUploadStatus.Completing, queued.Status);
        Assert.Equal(2, _queue.Items.Count);
        await CreateProcessor().MergePartsAsync(init.UploadId, ct);

        var completed = await service.GetStatusAsync(init.UploadId, ct);
        Assert.Equal(MultipartUploadStatus.Completed, completed!.Status);
        Assert.False(completed.CanRetryCompletion);
        Assert.Equal("hello", await File.ReadAllTextAsync(completed.PhysicalPath, ct));
        Assert.Empty(_parts.Items);
        Assert.Equal(before.Upload, Assert.Single(_limiters).GetSnapshot().Upload);
        Assert.Equal(before.Download, Assert.Single(_limiters).GetSnapshot().Download);
    }

    [Fact]
    public async Task MultipartBackgroundProcessor_TenantBusinessDenialIsNotRetryableFilesystemFailure()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        var init = await InitAsync(service, cancellationToken: ct);
        await UploadPartAsync(service, init.UploadId, 1, "he", ct);
        await UploadPartAsync(service, init.UploadId, 2, "ll", ct);
        await UploadPartAsync(service, init.UploadId, 3, "o", ct);
        await service.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        _nextMultipartCommitFailure = new SCP.StorageFSC.Data.StorageTenantUnavailableException();
        await Assert.ThrowsAsync<SCP.StorageFSC.Data.StorageTenantUnavailableException>(() => CreateProcessor().MergePartsAsync(init.UploadId, ct));
        var failed = await service.GetStatusAsync(init.UploadId, ct);
        Assert.False(failed!.CanRetryCompletion);
        Assert.Equal("complete.integrity_failed", failed.ErrorCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CompleteAsync(new() { UploadId = init.UploadId }, ct));
    }

    [Fact]
    public async Task GetStatus_ForAnotherTenantReturnsForbidden()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        _currentTenant.Current.TenantId = Guid.NewGuid();
        var controller = new MultipartController(sut, NullLogger<MultipartController>.Instance)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext() }
        };

        var result = Assert.IsAssignableFrom<ObjectResult>(await controller.GetStatus(init.UploadId, ct));

        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
    }

    [Theory]
    [InlineData(nameof(MultipartController.UploadPartByRoute))]
    [InlineData(nameof(MultipartController.UploadPart))]
    public async Task PartEndpoint_RejectsOversizedRequestBeforeModelBinding(string actionName)
    {
        var runtimeOptions = new SystemSettingsRuntimeOptions();
        runtimeOptions.UpdateMultipart(new() { MinPartSizeBytes = 1, MaxPartSizeBytes = 10 });
        var provider = new ServiceCollection().AddSingleton(runtimeOptions)
            .AddSingleton<ITenantAuthorizationService>(new TenantAuthorizationService(_currentTenant, null!))
            .BuildServiceProvider();
        var method = typeof(MultipartController).GetMethod(actionName)!;
        var factory = Assert.Single(method.GetCustomAttributes(typeof(TypeFilterAttribute), true).Cast<TypeFilterAttribute>(), attribute => typeof(IAsyncResourceFilter).IsAssignableFrom(attribute.ImplementationType));
        var filter = Assert.IsAssignableFrom<IAsyncResourceFilter>(factory.CreateInstance(provider));
        var httpContext = new DefaultHttpContext();
        httpContext.Request.ContentLength = 10 + 1024 * 1024 + 1;
        var context = new ResourceExecutingContext(new ActionContext(httpContext, new(), new ActionDescriptor()), [], []);
        var nextCalled = false;

        await filter.OnResourceExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ResourceExecutedContext(context, []));
        });

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, Assert.IsType<StatusCodeResult>(context.Result).StatusCode);
    }

    [Fact]
    public async Task CompleteAsync_WaitsForInFlightPartReplacement()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        await UploadPartAsync(sut, init.UploadId, 1, "he", ct);
        await UploadPartAsync(sut, init.UploadId, 2, "ll", ct);
        await UploadPartAsync(sut, init.UploadId, 3, "o", ct);
        using var content = new PausedReadStream("xx"u8.ToArray());
        var upload = sut.UploadPartAsync(new()
        {
            UploadId = init.UploadId, PartNumber = 1, Content = content, ContentLength = 2
        }, ct);
        await content.ReadStarted.Task.WaitAsync(ct);
        var complete = sut.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        try
        {
            Assert.False(complete.IsCompleted);
        }
        finally
        {
            content.Resume.SetResult();
            await upload;
            await complete;
        }
        await CreateProcessor().MergePartsAsync(init.UploadId, ct);
        var status = await sut.GetStatusAsync(init.UploadId, ct);
        Assert.Equal("xxllo", await File.ReadAllTextAsync(status!.PhysicalPath, ct));
        Assert.Single(_queue.Items);
    }

    [Fact]
    public async Task AbortAsync_DoesNotDeletePathsOutsideUploadDirectory()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        await UploadPartAsync(sut, init.UploadId, 1, "he", ct);
        var outsideDirectory = Path.Combine(_rootPath, "unrelated");
        Directory.CreateDirectory(outsideDirectory);
        var sentinelPath = Path.Combine(outsideDirectory, "keep.txt");
        await File.WriteAllTextAsync(sentinelPath, "keep", ct);
        Assert.Single(_sessions.Items).TempStoragePrefix = outsideDirectory;
        Assert.Single(_parts.Items).StorageKey = sentinelPath;

        await sut.AbortAsync(init.UploadId, ct);

        Assert.Equal("keep", await File.ReadAllTextAsync(sentinelPath, ct));
    }

    [Theory]
    [InlineData("init")]
    [InlineData("part")]
    [InlineData("status")]
    [InlineData("complete")]
    [InlineData("abort")]
    public async Task MultipartOperations_EnforceTokenPermissions(string operation)
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        _currentTenant.Current.CanRead = false;
        _currentTenant.Current.CanWrite = false;
        await Assert.ThrowsAsync<TenantAccessDeniedException>(async () =>
        {
            switch (operation)
            {
                case "init": await InitAsync(sut, cancellationToken: ct); break;
                case "part": await UploadPartAsync(sut, init.UploadId, 1, "he", ct); break;
                case "status": await sut.GetStatusAsync(init.UploadId, ct); break;
                case "complete": await sut.CompleteAsync(new() { UploadId = init.UploadId }, ct); break;
                case "abort": await sut.AbortAsync(init.UploadId, ct); break;
            }
        });
    }

    [Theory]
    [InlineData("too-many-parts")]
    [InlineData("overflow")]
    [InlineData("checksum")]
    [InlineData("expired")]
    [InlineData("non-utc")]
    [InlineData("far-future")]
    public async Task InitAsync_RejectsInvalidSessionMetadataWithoutPersisting(string scenario)
    {
        var ct = TestContext.Current.CancellationToken;
        var request = new InitMultipartUploadRequestDto
        {
            TenantId = _tenantId, FileName = "hello.txt", FileSize = 5, PartSize = 2
        };
        switch (scenario)
        {
            case "too-many-parts": request.FileSize = 20001; break;
            case "overflow": request.FileSize = long.MaxValue; break;
            case "checksum": request.ExpectedChecksumSha256 = "invalid"; break;
            case "expired": request.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1); break;
            case "non-utc": request.ExpiresAtUtc = DateTime.SpecifyKind(DateTime.UtcNow.AddHours(1), DateTimeKind.Local); break;
            case "far-future": request.ExpiresAtUtc = DateTime.UtcNow.AddDays(8); break;
        }

        await Assert.ThrowsAnyAsync<ArgumentException>(() => CreateService().InitAsync(request, ct));

        Assert.Empty(_sessions.Items);
    }

    [Fact]
    public void MultipartResponses_DoNotSerializePhysicalStoragePaths()
    {
        var status = System.Text.Json.JsonSerializer.Serialize(new MultipartUploadStatusDto
        {
            PhysicalPath = "private-path", TempStoragePrefix = "private-prefix"
        });
        var complete = System.Text.Json.JsonSerializer.Serialize(new CompleteMultipartUploadResultDto { PhysicalPath = "private-path" });
        var part = System.Text.Json.JsonSerializer.Serialize(new UploadMultipartPartResultDto { StorageKey = "private-key" });

        Assert.DoesNotContain("private-path", status);
        Assert.DoesNotContain("private-prefix", status);
        Assert.DoesNotContain("private-path", complete);
        Assert.DoesNotContain("private-key", part);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cleanup_ExpiresPendingUploadAndRemovesOnlyItsTemporaryFiles(bool legacySession)
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        await UploadPartAsync(sut, init.UploadId, 1, "he", ct);
        var session = Assert.Single(_sessions.Items);
        var uploadDirectory = session.TempStoragePrefix;
        session.ExpiresAtUtc = legacySession ? null : DateTime.UtcNow.AddMinutes(-1);
        if (legacySession)
        {
            // Simulate an existing pre-expiry session through its persisted creation timestamp.
            typeof(SCP.StorageFSC.Data.Models.EntityBase).GetProperty(nameof(session.CreatedUtc))!.SetValue(session, DateTime.UtcNow.AddDays(-2));
        }
        var unrelatedDirectory = Path.Combine(_rootPath, "unrelated");
        Directory.CreateDirectory(unrelatedDirectory);
        var sentinel = Path.Combine(unrelatedDirectory, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "keep", ct);
        session.TempStoragePrefix = unrelatedDirectory;
        var options = new SystemSettingsRuntimeOptions();
        options.UpdateCleanup(new() { Enabled = true, InitialDelay = TimeSpan.Zero, Interval = TimeSpan.FromDays(1) });
        await using var provider = new ServiceCollection()
            .AddSingleton<IMultipartUploadSessionRepository>(_sessions)
            .AddSingleton<IMultipartUploadPartRepository>(_parts)
            .AddSingleton(CreateApplicationPaths())
            .AddTransient<MultipartUploadExpirationService>()
            .AddSingleton<Microsoft.Extensions.Logging.ILogger<MultipartUploadExpirationService>>(NullLogger<MultipartUploadExpirationService>.Instance)
            .AddSingleton<SCP.StorageFSC.Data.Repositories.IBackgroundTaskRepository>(new CleanupBackgroundTaskRepository())
            .BuildServiceProvider();
        using var cleanup = new FileStorageCleanupBackgroundService(provider.GetRequiredService<IServiceScopeFactory>(),
            options, NullLogger<FileStorageCleanupBackgroundService>.Instance);
        await cleanup.StartAsync(ct);
        await _sessions.CleanupFinished.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await cleanup.StopAsync(ct);

        Assert.Equal(MultipartUploadStatus.Expired, session.Status);
        Assert.False(Directory.Exists(uploadDirectory));
        Assert.Empty(_parts.Items);
        Assert.Equal("keep", await File.ReadAllTextAsync(sentinel, ct));
    }

    [Fact]
    public async Task Cleanup_PreservesTerminalSessionWhenTemporaryFilesCannotBeDeleted()
    {
        if (!OperatingSystem.IsWindows())
            return; // Windows file sharing denies deletion while a reader holds the part open.
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        await UploadPartAsync(sut, init.UploadId, 1, "he", ct);
        var session = Assert.Single(_sessions.Items);
        session.Status = MultipartUploadStatus.Failed;
        session.FailedAtUtc = DateTime.UtcNow.AddDays(-60);
        using var lockedPart = new FileStream(Assert.Single(_parts.Items).StorageKey, FileMode.Open, FileAccess.Read, FileShare.Read);
        var options = new SystemSettingsRuntimeOptions();
        options.UpdateCleanup(new() { Enabled = true, InitialDelay = TimeSpan.Zero, Interval = TimeSpan.FromDays(1) });
        await using var provider = new ServiceCollection()
            .AddSingleton<IMultipartUploadSessionRepository>(_sessions)
            .AddSingleton<IMultipartUploadPartRepository>(_parts)
            .AddSingleton(CreateApplicationPaths())
            .AddTransient<MultipartUploadExpirationService>()
            .AddSingleton<Microsoft.Extensions.Logging.ILogger<MultipartUploadExpirationService>>(NullLogger<MultipartUploadExpirationService>.Instance)
            .AddSingleton<SCP.StorageFSC.Data.Repositories.IBackgroundTaskRepository>(new CleanupBackgroundTaskRepository())
            .BuildServiceProvider();
        var logger = new CleanupCompletionLogger();
        using var cleanup = new FileStorageCleanupBackgroundService(provider.GetRequiredService<IServiceScopeFactory>(),
            options, logger);
        await cleanup.StartAsync(ct);
        await logger.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await cleanup.StopAsync(ct);

        Assert.Single(_sessions.Items);
        Assert.Single(_parts.Items);
    }

    [Fact]
    public async Task MultipartBackgroundProcessor_DoesNotPublishSessionThatExpiredWhileQueued()
    {
        var ct = TestContext.Current.CancellationToken;
        var sut = CreateService();
        var init = await InitAsync(sut, cancellationToken: ct);
        await UploadPartAsync(sut, init.UploadId, 1, "he", ct);
        await UploadPartAsync(sut, init.UploadId, 2, "ll", ct);
        await UploadPartAsync(sut, init.UploadId, 3, "o", ct);
        await sut.CompleteAsync(new() { UploadId = init.UploadId }, ct);
        var session = Assert.Single(_sessions.Items);
        session.ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateProcessor().MergePartsAsync(init.UploadId, ct));

        Assert.Equal(MultipartUploadStatus.Expired, session.Status);
        Assert.False(Directory.Exists(Path.Combine(_rootPath, "data")));
        Assert.False(Directory.Exists(session.TempStoragePrefix));
        Assert.Empty(_parts.Items);
    }

    [Theory]
    [InlineData(nameof(MultipartController.UploadPartByRoute))]
    [InlineData(nameof(MultipartController.UploadPart))]
    public async Task PartEndpoint_RejectsReadOnlyTokenBeforeBufferingRequest(string actionName)
    {
        _currentTenant.Current.CanWrite = false;
        await using var provider = new ServiceCollection().AddSingleton(new SystemSettingsRuntimeOptions())
            .AddSingleton<ITenantAuthorizationService>(new TenantAuthorizationService(_currentTenant, null!))
            .BuildServiceProvider();
        var factory = Assert.Single(typeof(MultipartController).GetMethod(actionName)!
            .GetCustomAttributes(typeof(TypeFilterAttribute), true).Cast<TypeFilterAttribute>(),
            attribute => typeof(IAsyncResourceFilter).IsAssignableFrom(attribute.ImplementationType));
        var filter = Assert.IsAssignableFrom<IAsyncResourceFilter>(factory.CreateInstance(provider));
        var context = new ResourceExecutingContext(new ActionContext(new DefaultHttpContext(), new(), new ActionDescriptor()), [], []);
        var nextCalled = false;

        await filter.OnResourceExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ResourceExecutedContext(context, []));
        });

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
    }

    [Fact]
    public async Task NormalUpload_RejectsReadOnlyTokenBeforeBufferingRequest()
    {
        _currentTenant.Current.CanWrite = false;
        await using var provider = new ServiceCollection()
            .AddSingleton<ITenantAuthorizationService>(new TenantAuthorizationService(_currentTenant, null!))
            .BuildServiceProvider();
        var factory = Assert.Single(typeof(SCP.StorageFSC.Controllers.FileStorageController).GetMethod("Upload")!
            .GetCustomAttributes(typeof(TypeFilterAttribute), true).Cast<TypeFilterAttribute>(),
            attribute => typeof(IAsyncResourceFilter).IsAssignableFrom(attribute.ImplementationType));
        var filter = Assert.IsAssignableFrom<IAsyncResourceFilter>(factory.CreateInstance(provider));
        var context = new ResourceExecutingContext(new ActionContext(new DefaultHttpContext(), new(), new ActionDescriptor()), [], []);
        var nextCalled = false;

        await filter.OnResourceExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ResourceExecutedContext(context, []));
        });

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(context.Result).StatusCode);
    }

    public void Dispose()
    {
        foreach (var limiter in _limiters) limiter.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (Directory.Exists(_rootPath))
            Directory.Delete(_rootPath, recursive: true);
    }

    private FileStorageMultipartService CreateService()
    {
        var runtimeOptions = new SystemSettingsRuntimeOptions();
        runtimeOptions.UpdateMultipart(new MultipartSettingOptions
        {
            MinPartSizeBytes = 1,
            MaxPartSizeBytes = 10
        });

        var provider = new ServiceCollection()
            .AddSingleton<ITenantAuthorizationService>(new TenantAuthorizationService(_currentTenant, null!))
            .BuildServiceProvider();
        return ActivatorUtilities.CreateInstance<FileStorageMultipartService>(provider,
            _sessions,
            _parts,
            _queue,
            CreateTransferLimiter(),
            runtimeOptions,
            CreateApplicationPaths(),
            NullLogger<FileStorageMultipartService>.Instance,
            _storedFiles);
    }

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

    private MultipartUploadBackgroundTaskProcessor CreateProcessor()
    {
        return new MultipartUploadBackgroundTaskProcessor(
            _sessions,
            _parts,
            new TestFileStorageService(CreateApplicationPaths(), _storedFiles, () =>
            {
                var failure = _nextMultipartCommitFailure;
                _nextMultipartCommitFailure = null;
                return failure;
            }),
            CreateApplicationPaths(),
            NullLogger<MultipartUploadBackgroundTaskProcessor>.Instance);
    }

    private ApplicationPaths CreateApplicationPaths()
    {
        return new ApplicationPaths
        {
            BasePath = _rootPath,
            LogsPath = Path.Combine(_rootPath, "logs"),
            DataPath = Path.Combine(_rootPath, "data"),
            TempPath = Path.Combine(_rootPath, "temp")
        };
    }

    private Task<InitMultipartUploadResultDto> InitAsync(
        FileStorageMultipartService sut,
        string? expectedChecksum = null,
        CancellationToken cancellationToken = default)
    {
        return sut.InitAsync(new InitMultipartUploadRequestDto
        {
            TenantId = _tenantId,
            FileName = "hello.txt",
            FileSize = 5,
            PartSize = 2,
            ContentType = "text/plain",
            ExpectedChecksumSha256 = expectedChecksum
        }, cancellationToken);
    }

    private static Task<UploadMultipartPartResultDto> UploadPartAsync(
        FileStorageMultipartService sut,
        Guid uploadId,
        int partNumber,
        string content,
        CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return sut.UploadPartAsync(new UploadMultipartPartRequestDto
        {
            UploadId = uploadId,
            PartNumber = partNumber,
            Content = new MemoryStream(bytes),
            ContentLength = bytes.Length,
            PartChecksumSha256 = Sha256(bytes)
        }, cancellationToken);
    }

    private static string Sha256(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private sealed class CleanupCompletionLogger : Microsoft.Extensions.Logging.ILogger<FileStorageCleanupBackgroundService>
    {
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Information)
                Completed.TrySetResult();
        }
    }

    private sealed class CleanupBackgroundTaskRepository : SCP.StorageFSC.Data.Repositories.IBackgroundTaskRepository
    {
        public Task<int> DeleteCompletedOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<Guid> InsertIfNotExistsAsync(SCP.StorageFSC.Data.Models.BackgroundTask task, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SCP.StorageFSC.Data.Models.BackgroundTask?> GetByTaskIdAsync(Guid taskId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SCP.StorageFSC.Data.Models.BackgroundTask>> GetActiveAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SCP.StorageFSC.Data.Models.BackgroundTask>> GetCompletedAsync(int limit = 100, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> MarkRunningAsync(Guid taskId, DateTime startedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> MarkCompletedAsync(Guid taskId, DateTime completedAtUtc, string? resultSummary = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> MarkFailedAsync(Guid taskId, DateTime failedAtUtc, string errorMessage, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> MarkCanceledAsync(Guid taskId, DateTime canceledAtUtc, string? resultSummary = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> ExistsActiveAsync(short type, Guid? tenantId, Guid? valueId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class PausedReadStream(byte[] bytes) : MemoryStream(bytes)
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    private sealed class TestCurrentTenantAccessor : ICurrentTenantAccessor
    {
        public CurrentTenantContext Current { get; } = new() { CanRead = true, CanWrite = true, CanDelete = true };
        public CurrentTenantContext GetRequired() => Current;
    }

    private sealed class InMemoryMultipartUploadSessionRepository : IMultipartUploadSessionRepository
    {
        private readonly List<MultipartUploadSession> _items = [];
        public TaskCompletionSource CleanupFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<MultipartUploadSession> Items => _items;

        public Task<Guid> InsertAsync(MultipartUploadSession session, CancellationToken cancellationToken = default)
        {
            _items.Add(session);
            return Task.FromResult(session.Id);
        }

        public Task<MultipartUploadSession?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(session => session.Id == id));
        }

        public Task<MultipartUploadSession?> GetByUploadIdAsync(Guid uploadId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(session => session.UploadId == uploadId));
        }

        public Task<IReadOnlyList<MultipartUploadSession>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MultipartUploadSession>>(_items.Where(session => session.TenantId == tenantId).ToList());
        }

        public Task<IReadOnlyList<MultipartUploadSession>> GetExpiredPendingAsync(DateTime utcNow, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MultipartUploadSession>>(
                _items.Where(session =>
                    (session.ExpiresAtUtc ?? session.CreatedUtc.AddHours(24)) <= utcNow &&
                    session.Status is MultipartUploadStatus.Created or MultipartUploadStatus.Uploading).ToList());
        }

        public Task<IReadOnlyList<MultipartUploadSession>> GetByStatusAsync(
            MultipartUploadStatus status,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MultipartUploadSession>>(
                _items.Where(session => session.Status == status).ToList());
        }

        public Task<bool> UpdateAsync(MultipartUploadSession session, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Any(item => item.Id == session.Id));
        }

        public Task<bool> UpdateStatusAsync(
            Guid id,
            MultipartUploadStatus status,
            string? errorCode = null,
            string? errorMessage = null,
            DateTime? failedAtUtc = null,
            DateTime? completedAtUtc = null,
            Guid? storedFileId = null,
            CancellationToken cancellationToken = default)
        {
            var session = _items.FirstOrDefault(item => item.Id == id);
            if (session is null)
                return Task.FromResult(false);

            session.Status = status;
            session.ErrorCode = errorCode;
            session.ErrorMessage = errorMessage;
            session.FailedAtUtc = failedAtUtc;
            session.CompletedAtUtc = completedAtUtc;
            session.StoredFileId = storedFileId;
            session.MarkUpdated();
            return Task.FromResult(true);
        }

        public Task<bool> TouchUpdatedAsync(Guid id, DateTime updatedUtc, CancellationToken cancellationToken = default)
        {
            var session = _items.FirstOrDefault(item => item.Id == id);
            if (session is null)
                return Task.FromResult(false);

            session.MarkUpdated();
            return Task.FromResult(true);
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(session => session.Id == id) > 0);
        }

        public Task<int> DeleteTerminalOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default)
        {
            var removed = _items.RemoveAll(session =>
                (session.Status is MultipartUploadStatus.Completed
                    or MultipartUploadStatus.Aborted
                    or MultipartUploadStatus.Failed
                    or MultipartUploadStatus.Expired) &&
                (session.CompletedAtUtc ?? session.FailedAtUtc ?? session.UpdatedUtc ?? session.CreatedUtc) < cutoffUtc);

            CleanupFinished.TrySetResult();
            return Task.FromResult(removed);
        }
    }

    private sealed class TestFileStorageBackgroundTaskQueue : IFileStorageBackgroundTaskQueue
    {
        private readonly List<FileStorageBackgroundTask> _items = [];
        public IReadOnlyList<FileStorageBackgroundTask> Items => _items;

        public ValueTask QueueAsync(
            FileStorageBackgroundTask task,
            CancellationToken cancellationToken = default)
        {
            _items.Add(task);
            return ValueTask.CompletedTask;
        }

        public ValueTask<FileStorageBackgroundTask> DequeueAsync(CancellationToken cancellationToken)
        {
            return ValueTask.FromResult(_items[0]);
        }

        public ValueTask<bool> ExistTaskAsync(
            FileStorageBackgroundTaskType type,
            Guid? tenantId,
            Guid? valueId,
            CancellationToken cancellationToken = default)
        {
            var exists = _items.Any(t =>
                t.Type == type &&
                t.TenantId == tenantId &&
                (valueId == null || t.ValueId == valueId));
            return ValueTask.FromResult(exists);
        }
    }

    private sealed class InMemoryStoredFileRepository : SCP.StorageFSC.Data.Repositories.IStoredFileRepository
    {
        private readonly List<SCP.StorageFSC.Data.Models.StoredFile> _items = [];
        public IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile> Items => _items;

        public Task<Guid> InsertAsync(SCP.StorageFSC.Data.Models.StoredFile file, CancellationToken cancellationToken = default)
        {
            _items.Add(file);
            return Task.FromResult(file.Id);
        }

        public Task<SCP.StorageFSC.Data.Models.StoredFile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.Id == id));
        }

        public Task<SCP.StorageFSC.Data.Models.StoredFile?> GetBySha256Async(string sha256, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.Sha256 == sha256 && !file.IsDeleted));
        }

        public Task<SCP.StorageFSC.Data.Models.StoredFile?> GetByHashesAsync(string sha256, string crc32, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.Sha256 == sha256 && file.Crc32 == crc32 && !file.IsDeleted));
        }

        public Task<IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile>> GetActiveAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile>>(
                _items.Where(file => !file.IsDeleted).ToList());
        }

        public Task<bool> IncrementReferenceCountAsync(Guid id, CancellationToken cancellationToken = default)
        {
            var file = _items.FirstOrDefault(item => item.Id == id);
            if (file is null)
                return Task.FromResult(false);

            file.ReferenceCount++;
            return Task.FromResult(true);
        }

        public Task<bool> DecrementReferenceCountAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return DecrementReferenceCountAsync(id, 1, cancellationToken);
        }

        public Task<bool> DecrementReferenceCountAsync(Guid id, int amount, CancellationToken cancellationToken = default)
        {
            var file = _items.FirstOrDefault(item => item.Id == id);
            if (file is null)
                return Task.FromResult(false);

            file.ReferenceCount = Math.Max(0, file.ReferenceCount - amount);
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile>> GetOrphanFilesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile>>(
                _items.Where(file => file.ReferenceCount <= 0 && !file.IsDeleted).ToList());
        }

        public Task<bool> MarkDeletedAsync(Guid id, DateTime deletedUtc, CancellationToken cancellationToken = default)
        {
            var file = _items.FirstOrDefault(item => item.Id == id);
            if (file is null)
                return Task.FromResult(false);

            file.DeletedUtc = deletedUtc;
            file.IsDeleted = true;
            return Task.FromResult(true);
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(file => file.Id == id) > 0);
        }
    }

    private sealed class TestFileStorageService : SCP.StorageFSC.InterfacesService.IFileStorageService, IStagedFileStorageService
    {
        private readonly ApplicationPaths _applicationPaths;
        private readonly InMemoryStoredFileRepository _storedFiles;
        private readonly Func<Exception?> _commitFailure;

        public TestFileStorageService(ApplicationPaths applicationPaths, InMemoryStoredFileRepository storedFiles, Func<Exception?> commitFailure)
        {
            _applicationPaths = applicationPaths;
            _storedFiles = storedFiles;
            _commitFailure = commitFailure;
        }

        public Task<SCP.StorageFSC.Data.Dto.SaveFileResult> SaveFileAsync(
            SCP.StorageFSC.Data.Dto.SaveFileRequest request,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<SCP.StorageFSC.Data.Models.StoredFile> StoreTemporaryFileAsync(
            string tempFilePath,
            string originalFileName,
            string? contentType,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("Multipart completion must consume the verified staged artifact.");
        }

        async Task<StorageCommitResult> IStagedFileStorageService.CommitMultipartAsync(
            MultipartUploadSession session, StagedFile staged, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_commitFailure() is { } failure) throw failure;
            var relativePath = scp.filestorage.Common.FileStoragePathBuilder
                .BuildStorageRelativePath(staged.Sha256, session.OriginalFileName)
                .Replace('\\', '/');
            var finalPath = Path.Combine(_applicationPaths.DataPath, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
            File.Move(staged.TemporaryPath, finalPath, overwrite: true);
            staged.DetachPath();

            var stored = new SCP.StorageFSC.Data.Models.StoredFile
            {
                Sha256 = staged.Sha256,
                Crc32 = staged.Crc32,
                FileSize = staged.Size,
                PhysicalPath = relativePath,
                OriginalFileName = Path.GetFileName(session.OriginalFileName),
                ContentType = session.ContentType,
                ReferenceCount = 1,
                CreatedUtc = DateTime.UtcNow,
                IsDeleted = false
            };
            await _storedFiles.InsertAsync(stored, cancellationToken);
            session.Status = MultipartUploadStatus.Completed;
            session.StoredFileId = stored.Id;
            session.FinalChecksumSha256 = stored.Sha256;
            session.CompletedAtUtc = DateTime.UtcNow;
            return new(stored, new SCP.StorageFSC.Data.Models.TenantFile
            {
                TenantId = session.TenantId, StoredFileId = stored.Id, FileGuid = session.UploadId,
                FileName = session.OriginalFileName, IsActive = true
            }, false);
        }

        public Task<SCP.StorageFSC.Data.Dto.StoredTenantFileDto?> GetFileInfoAsync(
            Guid fileGuid,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<SCP.StorageFSC.Data.Dto.StoredTenantFileDto>> GetFilesAsync(
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<SCP.StorageFSC.Data.Dto.FileContentResult?> OpenReadAsync(
            Guid fileGuid,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> DeleteFileAsync(
            Guid fileGuid,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<int> DeleteOrphanFilesAsync(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    private sealed class InMemoryMultipartUploadPartRepository : IMultipartUploadPartRepository
    {
        private readonly List<MultipartUploadPart> _items = [];
        public IReadOnlyList<MultipartUploadPart> Items => _items;

        public Task<Guid> InsertAsync(MultipartUploadPart part, CancellationToken cancellationToken = default)
        {
            _items.Add(part);
            return Task.FromResult(part.Id);
        }

        public Task<MultipartUploadPart?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(part => part.Id == id));
        }

        public Task<MultipartUploadPart?> GetByPublicIdAsync(Guid publicId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(part => part.Id == publicId));
        }

        public Task<MultipartUploadPart?> GetBySessionAndPartNumberAsync(
            Guid multipartUploadSessionId,
            int partNumber,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(part =>
                part.MultipartUploadSessionId == multipartUploadSessionId &&
                part.PartNumber == partNumber));
        }

        public Task<IReadOnlyList<MultipartUploadPart>> GetBySessionIdAsync(
            Guid multipartUploadSessionId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MultipartUploadPart>>(
                _items.Where(part => part.MultipartUploadSessionId == multipartUploadSessionId).ToList());
        }

        public Task<int> CountUploadedPartsAsync(Guid multipartUploadSessionId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Count(part =>
                part.MultipartUploadSessionId == multipartUploadSessionId &&
                part.Status is MultipartUploadPartStatus.Uploaded or MultipartUploadPartStatus.Verified));
        }

        public Task<Guid> UpsertAsync(MultipartUploadPart part, CancellationToken cancellationToken = default)
        {
            var existing = _items.FindIndex(item => item.Id == part.Id);
            if (existing >= 0)
                _items[existing] = part;
            else
                _items.Add(part);

            return Task.FromResult(part.Id);
        }

        public Task<bool> UpdateAsync(MultipartUploadPart part, CancellationToken cancellationToken = default)
        {
            var existing = _items.FindIndex(item => item.Id == part.Id);
            if (existing < 0)
                return Task.FromResult(false);

            _items[existing] = part;
            return Task.FromResult(true);
        }

        public Task<bool> UpdateStatusAsync(
            Guid id,
            MultipartUploadPartStatus status,
            DateTime? uploadedAtUtc = null,
            string? errorMessage = null,
            int? retryCount = null,
            DateTime? lastFailedAtUtc = null,
            string? checksumSha256 = null,
            string? providerPartETag = null,
            CancellationToken cancellationToken = default)
        {
            var part = _items.FirstOrDefault(item => item.Id == id);
            if (part is null)
                return Task.FromResult(false);

            part.Status = status;
            part.UploadedAtUtc = uploadedAtUtc;
            part.ErrorMessage = errorMessage;
            part.RetryCount = retryCount ?? part.RetryCount;
            part.LastFailedAtUtc = lastFailedAtUtc;
            part.ChecksumSha256 = checksumSha256;
            part.ProviderPartETag = providerPartETag;
            return Task.FromResult(true);
        }

        public Task<bool> DeleteBySessionIdAsync(Guid multipartUploadSessionId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(part => part.MultipartUploadSessionId == multipartUploadSessionId) > 0);
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(part => part.Id == id) > 0);
        }
    }
}
