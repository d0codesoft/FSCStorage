// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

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

/// <summary>
/// Exercises multipart session transitions, commit and retry behavior, limits, tenant access, and cleanup using test repositories and temporary files.
/// </summary>
public sealed class FileStorageMultipartServiceTests : IDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _rootPath = Path.Combine(Path.GetTempPath(), "scp-multipart-tests", Guid.NewGuid().ToString("N"));
    /// <summary>
    /// Test repository that holds the multipart sessions and their statuses.
    /// </summary>
    private readonly InMemoryMultipartUploadSessionRepository _sessions = new();
    /// <summary>
    /// Test repository that holds uploaded part metadata.
    /// </summary>
    private readonly InMemoryMultipartUploadPartRepository _parts = new();
    /// <summary>
    /// Fixture repository containing the metadata for stored physical objects.
    /// </summary>
    private readonly InMemoryStoredFileRepository _storedFiles = new();
    /// <summary>
    /// Captures background work scheduled by the multipart service.
    /// </summary>
    private readonly TestFileStorageBackgroundTaskQueue _queue = new();
    /// <summary>
    /// Internal ID of the default tenant for multipart service calls.
    /// </summary>
    private readonly Guid _tenantId = Guid.NewGuid();

    /// <summary>
    /// Fixture identity source used to change the tenant under test.
    /// </summary>
    private readonly TestCurrentTenantAccessor _currentTenant = new();
    /// <summary>
    /// Transfer limiters retained so teardown can release their timers and leases.
    /// </summary>
    private readonly List<FileTransferLimiter> _limiters = [];
    /// <summary>
    /// Optional error to inject into the next multipart commit.
    /// </summary>
    private Exception? _nextMultipartCommitFailure;

    /// <summary>
    /// Creates the temporary paths and fixture services used for each multipart test.
    /// </summary>
    public FileStorageMultipartServiceTests()
    {
        _currentTenant.Current.TenantId = _tenantId;
        Directory.CreateDirectory(_rootPath);
    }

    /// <summary>
    /// Verifies that multipart initialization persists a session with the part count calculated from the configured size.
    /// </summary>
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

    /// <summary>
    /// Verifies that accepting a part stores its content and advances the session to uploading.
    /// </summary>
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

    /// <summary>
    /// Verifies that accepting a trusted staged part moves its content without rereading the original staged stream.
    /// </summary>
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

    /// <summary>
    /// Verifies that completing a session with every part present enqueues a background merge.
    /// </summary>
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

    /// <summary>
    /// Verifies that the background merge publishes the assembled file and removes the temporary parts.
    /// </summary>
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

    /// <summary>
    /// Verifies that aborting a session removes its staged parts and records its aborted status.
    /// </summary>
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

    /// <summary>
    /// Verifies that a multipart operation cannot access another tenant's session.
    /// </summary>
    /// <param name="operation">Multipart operation to invoke under the other tenant's context.</param>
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

    /// <summary>
    /// Verifies that a replacement submitted during completion is rejected and retains the current part.
    /// </summary>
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

    /// <summary>
    /// Verifies that failure to replace a part leaves the original staged content available.
    /// </summary>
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

    /// <summary>
    /// Verifies that the upload stops reading after detecting content beyond the declared part size.
    /// </summary>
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

    /// <summary>
    /// Verifies that the merge checks content integrity before publishing a file.
    /// </summary>
    /// <param name="tamperPart">Whether to tamper with the staged part before merging.</param>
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

    /// <summary>
    /// Verifies that a modified part length prevents publication and propagates the merge error.
    /// </summary>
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

    /// <summary>
    /// Verifies that a merge interrupted by a commit failure can retry from staged files without counting another network transfer.
    /// </summary>
    /// <param name="permissionFailure">Whether to simulate a permissions failure in the commit path.</param>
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

    /// <summary>
    /// Verifies that a tenant policy rejection receives a nonretryable result distinct from temporary filesystem failures.
    /// </summary>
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

    /// <summary>
    /// Verifies that querying another tenant's session yields a forbidden response.
    /// </summary>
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

    /// <summary>
    /// Verifies that an oversized part request is rejected before MVC binds the upload body.
    /// </summary>
    /// <param name="actionName">Part action whose request limit is exercised.</param>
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

    /// <summary>
    /// Verifies that session completion waits until an active replacement finishes before it schedules a merge.
    /// </summary>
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

    /// <summary>
    /// Verifies that aborting a session protects files outside its multipart directory even when a stored part points there.
    /// </summary>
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

    /// <summary>
    /// Verifies that multipart operations require the API token permission needed for the selected action.
    /// </summary>
    /// <param name="operation">Multipart operation whose permission check is exercised.</param>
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

    /// <summary>
    /// Verifies that invalid initialization data is rejected before a session is stored.
    /// </summary>
    /// <param name="scenario">Initialization metadata case to arrange before invoking the service.</param>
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

    /// <summary>
    /// Verifies that multipart responses omit filesystem paths from client-visible JSON.
    /// </summary>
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

    /// <summary>
    /// Verifies that expiry marks the pending session and removes only the files belonging to that session.
    /// </summary>
    /// <param name="legacySession">Whether the session uses the legacy staging layout.</param>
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

    /// <summary>
    /// Verifies that cleanup retains a terminal session so files that could not be removed can be retried.
    /// </summary>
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

    /// <summary>
    /// Verifies that a session expiring while queued is prevented from publishing assembled content.
    /// </summary>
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

    /// <summary>
    /// Verifies that a read-only token is rejected before the endpoint buffers the multipart request.
    /// </summary>
    /// <param name="actionName">Part action whose early authorization check is exercised.</param>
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

    /// <summary>
    /// Verifies that a read-only token is rejected before the single-upload request body is buffered.
    /// </summary>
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

    /// <summary>
    /// Releases the fixture's transfer resources and removes its temporary files.
    /// </summary>
    public void Dispose()
    {
        foreach (var limiter in _limiters) limiter.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (Directory.Exists(_rootPath))
            Directory.Delete(_rootPath, recursive: true);
    }

    /// <summary>
    /// Constructs the multipart service with fixture paths, repositories, and transfer settings.
    /// </summary>
    /// <returns>Service ready to accept requests under the fixture tenant.</returns>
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

    /// <summary>
    /// Constructs the background merge processor with fixture repositories and a fault-injectable commit path.
    /// </summary>
    /// <returns>Processor ready to handle queued multipart work.</returns>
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

    /// <summary>
    /// Builds the fixture locations for staging and storage content.
    /// </summary>
    /// <returns>Application paths rooted inside this test's temporary directory.</returns>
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

    /// <summary>
    /// Initializes the common five-byte fixture upload under the default tenant.
    /// </summary>
    /// <param name="sut">Multipart service under test.</param>
    /// <param name="expectedChecksum">Expected checksum to validate when supplied.</param>
    /// <param name="cancellationToken">Token forwarded to the initialization call.</param>
    /// <returns>Initialization result identifying the new upload session.</returns>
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

    /// <summary>
    /// Submits the UTF-8 contents of one fixture part to an active upload.
    /// </summary>
    /// <param name="sut">Multipart service under test.</param>
    /// <param name="uploadId">Upload session receiving the part.</param>
    /// <param name="partNumber">Part ordinal used in the request.</param>
    /// <param name="content">Text encoded as the part body.</param>
    /// <param name="cancellationToken">Token forwarded to the upload.</param>
    /// <returns>Result produced when accepting the part.</returns>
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

    /// <summary>
    /// Computes the fingerprint used to verify assembled multipart bytes.
    /// </summary>
    /// <param name="bytes">Input bytes to hash.</param>
    /// <returns>Uppercase hexadecimal SHA-256 digest.</returns>
    private static string Sha256(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    /// <summary>
    /// Signals when the cleanup worker logs completion so a test can wait for the background pass.
    /// </summary>
    private sealed class CleanupCompletionLogger : Microsoft.Extensions.Logging.ILogger<FileStorageCleanupBackgroundService>
    {
        /// <summary>
        /// Gets the signal set when the cleanup worker logs completion.
        /// </summary>
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Accepts scope creation without retaining a logging scope.
        /// </summary>
        /// <typeparam name="TState">Type of the scope state supplied by the caller.</typeparam>
        /// <param name="state">Scope state supplied by the logging caller.</param>
        /// <returns>Null because this test logger does not track scope state.</returns>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        /// <summary>
        /// Enables every level so the test logger can observe events regardless of severity.
        /// </summary>
        /// <param name="logLevel">Severity of the log event.</param>
        /// <returns>True for every log level.</returns>
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        /// <summary>
        /// Signals cleanup completion when the worker emits an informational log event.
        /// </summary>
        /// <typeparam name="TState">Type of the log state supplied by the worker.</typeparam>
        /// <param name="logLevel">Severity of the log event.</param>
        /// <param name="eventId">Event ID supplied with the message.</param>
        /// <param name="state">Event state supplied by the worker and unused by this logger.</param>
        /// <param name="exception">Optional exception associated with the log message.</param>
        /// <param name="formatter">Formatter supplied by the worker and unused by the completion signal.</param>
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Information)
                Completed.TrySetResult();
        }
    }

    /// <summary>
    /// Stands in for the background-task repository when the cleanup worker is started in multipart tests.
    /// </summary>
    private sealed class CleanupBackgroundTaskRepository : SCP.StorageFSC.Data.Repositories.IBackgroundTaskRepository
    {
        /// <summary>
        /// Accepts cleanup of completed task rows without deleting records.
        /// </summary>
        /// <param name="cutoffUtc">UTC threshold for selecting older records.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Zero because the fake does not retain completed tasks.</returns>
        public Task<int> DeleteCompletedOlderThanAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default) => Task.FromResult(0);
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="task">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<Guid> InsertIfNotExistsAsync(SCP.StorageFSC.Data.Models.BackgroundTask task, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="taskId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<SCP.StorageFSC.Data.Models.BackgroundTask?> GetByTaskIdAsync(Guid taskId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<IReadOnlyList<SCP.StorageFSC.Data.Models.BackgroundTask>> GetActiveAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="limit">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<IReadOnlyList<SCP.StorageFSC.Data.Models.BackgroundTask>> GetCompletedAsync(int limit = 100, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="taskId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="startedAtUtc">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> MarkRunningAsync(Guid taskId, DateTime startedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="taskId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="completedAtUtc">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="resultSummary">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> MarkCompletedAsync(Guid taskId, DateTime completedAtUtc, string? resultSummary = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="taskId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="failedAtUtc">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="errorMessage">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> MarkFailedAsync(Guid taskId, DateTime failedAtUtc, string errorMessage, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="taskId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="canceledAtUtc">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="resultSummary">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> MarkCanceledAsync(Guid taskId, DateTime canceledAtUtc, string? resultSummary = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="type">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="tenantId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="valueId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> ExistsActiveAsync(short type, Guid? tenantId, Guid? valueId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// Holds a staged read so one multipart operation can pause while another begins.
    /// </summary>
    /// <param name="bytes">Contents returned by the underlying memory stream after the pause.</param>
    private sealed class PausedReadStream(byte[] bytes) : MemoryStream(bytes)
    {
        /// <summary>
        /// Gets the signal set when a read reaches its pause point.
        /// </summary>
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Gets the signal the test sets to unblock the paused read.
        /// </summary>
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Signals that the read began and waits for the test to release it before consuming bytes.
        /// </summary>
        /// <param name="buffer">Destination buffer for the bytes read.</param>
        /// <param name="cancellationToken">Token checked before or during the read.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            await Resume.Task.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    /// <summary>
    /// Lets the tests set the current tenant directly to exercise access checks under different identities.
    /// </summary>
    private sealed class TestCurrentTenantAccessor : ICurrentTenantAccessor
    {
        /// <summary>
        /// Gets the identity exposed by the fixture's tenant accessor.
        /// </summary>
        public CurrentTenantContext Current { get; } = new() { CanRead = true, CanWrite = true, CanDelete = true };
        /// <summary>
        /// Reads the tenant context installed by the fixture.
        /// </summary>
        /// <returns>The selected test tenant context.</returns>
        public CurrentTenantContext GetRequired() => Current;
    }

    /// <summary>
    /// Tracks multipart session rows in memory for tests of session state and expiration.
    /// </summary>
    private sealed class InMemoryMultipartUploadSessionRepository : IMultipartUploadSessionRepository
    {
        /// <summary>
        /// Fixture collection of multipart session records.
        /// </summary>
        private readonly List<MultipartUploadSession> _items = [];
        /// <summary>
        /// Gets the completion signal for the fixture cleanup operation.
        /// </summary>
        public TaskCompletionSource CleanupFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Gets the fixture's current multipart session records for test assertions.
        /// </summary>
        public IReadOnlyList<MultipartUploadSession> Items => _items;

        /// <summary>
        /// Appends a multipart session to the in-memory fixture.
        /// </summary>
        /// <param name="session">Multipart upload session record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The internal ID of the supplied record.</returns>
        public Task<Guid> InsertAsync(MultipartUploadSession session, CancellationToken cancellationToken = default)
        {
            _items.Add(session);
            return Task.FromResult(session.Id);
        }

        /// <summary>
        /// Looks up a fixture multipart session by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<MultipartUploadSession?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(session => session.Id == id));
        }

        /// <summary>
        /// Looks up a fixture multipart session by public upload ID.
        /// </summary>
        /// <param name="uploadId">Public ID of the multipart session.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<MultipartUploadSession?> GetByUploadIdAsync(Guid uploadId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(session => session.UploadId == uploadId));
        }

        /// <summary>
        /// Lists the multipart session records for the selected tenant.
        /// </summary>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<MultipartUploadSession>> GetByTenantIdAsync(Guid tenantId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MultipartUploadSession>>(_items.Where(session => session.TenantId == tenantId).ToList());
        }

        /// <summary>
        /// Lists expired fixture sessions still waiting for upload, using a 24-hour expiry when no timestamp was set.
        /// </summary>
        /// <param name="utcNow">UTC time used to determine expiration.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>New list of sessions in the created or uploading state that meet the expiry test.</returns>
        public Task<IReadOnlyList<MultipartUploadSession>> GetExpiredPendingAsync(DateTime utcNow, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MultipartUploadSession>>(
                _items.Where(session =>
                    (session.ExpiresAtUtc ?? session.CreatedUtc.AddHours(24)) <= utcNow &&
                    session.Status is MultipartUploadStatus.Created or MultipartUploadStatus.Uploading).ToList());
        }

        /// <summary>
        /// Lists the multipart session records with the requested status.
        /// </summary>
        /// <param name="status">Lifecycle state to match or store.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<MultipartUploadSession>> GetByStatusAsync(
            MultipartUploadStatus status,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MultipartUploadSession>>(
                _items.Where(session => session.Status == status).ToList());
        }

        /// <summary>
        /// Checks for an existing multipart session ID without replacing the fixture row.
        /// </summary>
        /// <param name="session">Multipart upload session record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the record's ID exists, otherwise false.</returns>
        public Task<bool> UpdateAsync(MultipartUploadSession session, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Any(item => item.Id == session.Id));
        }

        /// <summary>
        /// Applies status and terminal metadata to a session in the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="status">Lifecycle state to match or store.</param>
        /// <param name="errorCode">Optional error code to store on the session.</param>
        /// <param name="errorMessage">Optional error detail to store on the record.</param>
        /// <param name="failedAtUtc">UTC time of failure when supplied.</param>
        /// <param name="completedAtUtc">UTC completion time when supplied.</param>
        /// <param name="storedFileId">Stored file ID written to the session, or null to clear it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the session exists and was updated, otherwise false.</returns>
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

        /// <summary>
        /// Refreshes the fixture session's update time using the model clock.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="updatedUtc">Requested timestamp, ignored in favor of the model's update clock.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if a session with the specified ID exists, otherwise false.</returns>
        public Task<bool> TouchUpdatedAsync(Guid id, DateTime updatedUtc, CancellationToken cancellationToken = default)
        {
            var session = _items.FirstOrDefault(item => item.Id == id);
            if (session is null)
                return Task.FromResult(false);

            session.MarkUpdated();
            return Task.FromResult(true);
        }

        /// <summary>
        /// Removes matching multipart session records from the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one row was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(session => session.Id == id) > 0);
        }

        /// <summary>
        /// Removes terminal fixture sessions older than the threshold and then signals that cleanup finished.
        /// </summary>
        /// <param name="cutoffUtc">UTC threshold for selecting older records.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Number of sessions removed.</returns>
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

    /// <summary>
    /// Captures requests to process file storage work without running a hosted background worker.
    /// </summary>
    private sealed class TestFileStorageBackgroundTaskQueue : IFileStorageBackgroundTaskQueue
    {
        /// <summary>
        /// Fixture collection of queued storage work.
        /// </summary>
        private readonly List<FileStorageBackgroundTask> _items = [];
        /// <summary>
        /// Gets the fixture's current queued storage work for test assertions.
        /// </summary>
        public IReadOnlyList<FileStorageBackgroundTask> Items => _items;

        /// <summary>
        /// Appends work to the fixture's list of scheduled tasks.
        /// </summary>
        /// <param name="task">Task requested by the caller.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        public ValueTask QueueAsync(
            FileStorageBackgroundTask task,
            CancellationToken cancellationToken = default)
        {
            _items.Add(task);
            return ValueTask.CompletedTask;
        }

        /// <summary>
        /// Reads the first captured work item without removing it.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first captured task.</returns>
        /// <exception cref="ArgumentOutOfRangeException">When no task has been captured.</exception>
        public ValueTask<FileStorageBackgroundTask> DequeueAsync(CancellationToken cancellationToken)
        {
            return ValueTask.FromResult(_items[0]);
        }

        /// <summary>
        /// Checks captured work for the selected task type and tenant, optionally matching a work item ID.
        /// </summary>
        /// <param name="type">Background task type to search for.</param>
        /// <param name="tenantId">Internal tenant ID to match.</param>
        /// <param name="valueId">Optional work item ID used to narrow the match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if a captured task matches the filters, otherwise false.</returns>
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

    /// <summary>
    /// Keeps stored-file metadata in memory for tests of content lookup, references, and cleanup.
    /// </summary>
    private sealed class InMemoryStoredFileRepository : SCP.StorageFSC.Data.Repositories.IStoredFileRepository
    {
        /// <summary>
        /// Fixture collection of physical object metadata.
        /// </summary>
        private readonly List<SCP.StorageFSC.Data.Models.StoredFile> _items = [];
        /// <summary>
        /// Gets the fixture's current physical object metadata for test assertions.
        /// </summary>
        public IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile> Items => _items;

        /// <summary>
        /// Appends a stored file to the in-memory fixture.
        /// </summary>
        /// <param name="file">Stored physical file metadata.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The internal ID of the supplied record.</returns>
        public Task<Guid> InsertAsync(SCP.StorageFSC.Data.Models.StoredFile file, CancellationToken cancellationToken = default)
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
        public Task<SCP.StorageFSC.Data.Models.StoredFile?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.Id == id));
        }

        /// <summary>
        /// Looks up a fixture stored file by SHA-256 fingerprint.
        /// </summary>
        /// <param name="sha256">SHA-256 fingerprint to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<SCP.StorageFSC.Data.Models.StoredFile?> GetBySha256Async(string sha256, CancellationToken cancellationToken = default)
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
        public Task<SCP.StorageFSC.Data.Models.StoredFile?> GetByHashesAsync(string sha256, string crc32, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(file => file.Sha256 == sha256 && file.Crc32 == crc32 && !file.IsDeleted));
        }

        /// <summary>
        /// Lists the stored file records that remain active.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile>> GetActiveAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile>>(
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
            var file = _items.FirstOrDefault(item => item.Id == id);
            if (file is null)
                return Task.FromResult(false);

            file.ReferenceCount++;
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
            var file = _items.FirstOrDefault(item => item.Id == id);
            if (file is null)
                return Task.FromResult(false);

            file.ReferenceCount = Math.Max(0, file.ReferenceCount - amount);
            return Task.FromResult(true);
        }

        /// <summary>
        /// Lists fixture files that still have metadata but no positive reference count.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of undeleted files with a reference count of zero or less.</returns>
        public Task<IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile>> GetOrphanFilesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<SCP.StorageFSC.Data.Models.StoredFile>>(
                _items.Where(file => file.ReferenceCount <= 0 && !file.IsDeleted).ToList());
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
            var file = _items.FirstOrDefault(item => item.Id == id);
            if (file is null)
                return Task.FromResult(false);

            file.DeletedUtc = deletedUtc;
            file.IsDeleted = true;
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
    /// Provides a controllable storage backend for testing multipart merge commit outcomes.
    /// </summary>
    private sealed class TestFileStorageService : SCP.StorageFSC.InterfacesService.IFileStorageService, IStagedFileStorageService
    {
        /// <summary>
        /// Paths used to locate content published by the test storage backend.
        /// </summary>
        private readonly ApplicationPaths _applicationPaths;
        /// <summary>
        /// Fixture repository containing the metadata for stored physical objects.
        /// </summary>
        private readonly InMemoryStoredFileRepository _storedFiles;
        /// <summary>
        /// Callback that supplies an optional failure for the next storage commit.
        /// </summary>
        private readonly Func<Exception?> _commitFailure;

        /// <summary>
        /// Initializes the fixture storage backend with its storage paths, repository, and fault injection callback.
        /// </summary>
        /// <param name="applicationPaths">Paths for fixture storage content.</param>
        /// <param name="storedFiles">Repository for metadata describing test content.</param>
        /// <param name="commitFailure">Callback returning the commit error to inject, or null for the normal fixture commit.</param>
        public TestFileStorageService(ApplicationPaths applicationPaths, InMemoryStoredFileRepository storedFiles, Func<Exception?> commitFailure)
        {
            _applicationPaths = applicationPaths;
            _storedFiles = storedFiles;
            _commitFailure = commitFailure;
        }

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="request">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<SCP.StorageFSC.Data.Dto.SaveFileResult> SaveFileAsync(
            SCP.StorageFSC.Data.Dto.SaveFileRequest request,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="tempFilePath">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="originalFileName">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="contentType">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<SCP.StorageFSC.Data.Models.StoredFile> StoreTemporaryFileAsync(
            string tempFilePath,
            string originalFileName,
            string? contentType,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException("Multipart completion must consume the verified staged artifact.");
        }

        /// <summary>
        /// Publishes the staged test content and records its commit, unless a failure is injected.
        /// </summary>
        /// <param name="session">Multipart session whose assembled content is being committed.</param>
        /// <param name="staged">Staged file produced by the background merge.</param>
        /// <param name="cancellationToken">Token checked before committing.</param>
        /// <returns>Result reported to the merge processor after publication.</returns>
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

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="fileGuid">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<SCP.StorageFSC.Data.Dto.StoredTenantFileDto?> GetFileInfoAsync(
            Guid fileGuid,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<IReadOnlyList<SCP.StorageFSC.Data.Dto.StoredTenantFileDto>> GetFilesAsync(
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="fileGuid">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<SCP.StorageFSC.Data.Dto.FileContentResult?> OpenReadAsync(
            Guid fileGuid,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="fileGuid">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> DeleteFileAsync(
            Guid fileGuid,
            CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<int> DeleteOrphanFilesAsync(CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// Tracks staged part metadata in memory so upload, replacement, merge, and cleanup tests can inspect it.
    /// </summary>
    private sealed class InMemoryMultipartUploadPartRepository : IMultipartUploadPartRepository
    {
        /// <summary>
        /// Fixture collection of uploaded part records.
        /// </summary>
        private readonly List<MultipartUploadPart> _items = [];
        /// <summary>
        /// Gets the fixture's current uploaded part records for test assertions.
        /// </summary>
        public IReadOnlyList<MultipartUploadPart> Items => _items;

        /// <summary>
        /// Appends a multipart part to the in-memory fixture.
        /// </summary>
        /// <param name="part">Multipart upload part record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The internal ID of the supplied record.</returns>
        public Task<Guid> InsertAsync(MultipartUploadPart part, CancellationToken cancellationToken = default)
        {
            _items.Add(part);
            return Task.FromResult(part.Id);
        }

        /// <summary>
        /// Looks up a fixture multipart part by internal ID.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<MultipartUploadPart?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(part => part.Id == id));
        }

        /// <summary>
        /// Looks up an uploaded part using its public ID in the fixture collection.
        /// </summary>
        /// <param name="publicId">Public part ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by the fixture.</param>
        /// <returns>First matching part, or null when the ID is absent.</returns>
        public Task<MultipartUploadPart?> GetByPublicIdAsync(Guid publicId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(part => part.Id == publicId));
        }

        /// <summary>
        /// Looks up a fixture multipart part by session ID and part number.
        /// </summary>
        /// <param name="multipartUploadSessionId">Internal ID of the session owning the part.</param>
        /// <param name="partNumber">Part number within the session.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The first matching record, or null if none matches.</returns>
        public Task<MultipartUploadPart?> GetBySessionAndPartNumberAsync(
            Guid multipartUploadSessionId,
            int partNumber,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.FirstOrDefault(part =>
                part.MultipartUploadSessionId == multipartUploadSessionId &&
                part.PartNumber == partNumber));
        }

        /// <summary>
        /// Lists the multipart part records belonging to the selected session.
        /// </summary>
        /// <param name="multipartUploadSessionId">Internal ID of the session owning the part.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>A new list of matching records, or an empty list if none match.</returns>
        public Task<IReadOnlyList<MultipartUploadPart>> GetBySessionIdAsync(
            Guid multipartUploadSessionId,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<MultipartUploadPart>>(
                _items.Where(part => part.MultipartUploadSessionId == multipartUploadSessionId).ToList());
        }

        /// <summary>
        /// Counts uploaded or verified part records for the fixture session.
        /// </summary>
        /// <param name="multipartUploadSessionId">Internal ID of the session owning the part.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Number of matching parts.</returns>
        public Task<int> CountUploadedPartsAsync(Guid multipartUploadSessionId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.Count(part =>
                part.MultipartUploadSessionId == multipartUploadSessionId &&
                part.Status is MultipartUploadPartStatus.Uploaded or MultipartUploadPartStatus.Verified));
        }

        /// <summary>
        /// Stores the multipart part in the fixture, replacing a record with the same ID.
        /// </summary>
        /// <param name="part">Multipart upload part record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>The ID of the stored part.</returns>
        public Task<Guid> UpsertAsync(MultipartUploadPart part, CancellationToken cancellationToken = default)
        {
            var existing = _items.FindIndex(item => item.Id == part.Id);
            if (existing >= 0)
                _items[existing] = part;
            else
                _items.Add(part);

            return Task.FromResult(part.Id);
        }

        /// <summary>
        /// Replaces an existing multipart part in the fixture.
        /// </summary>
        /// <param name="part">Multipart upload part record.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the existing record was replaced, or false if its ID is absent.</returns>
        public Task<bool> UpdateAsync(MultipartUploadPart part, CancellationToken cancellationToken = default)
        {
            var existing = _items.FindIndex(item => item.Id == part.Id);
            if (existing < 0)
                return Task.FromResult(false);

            _items[existing] = part;
            return Task.FromResult(true);
        }

        /// <summary>
        /// Updates a fixture part's lifecycle state, timing, and integrity information.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="status">Lifecycle state to match or store.</param>
        /// <param name="uploadedAtUtc">UTC upload time when supplied.</param>
        /// <param name="errorMessage">Optional error detail to store on the record.</param>
        /// <param name="retryCount">Replacement retry count, or null to preserve the stored count.</param>
        /// <param name="lastFailedAtUtc">UTC time of the most recent failed attempt when supplied.</param>
        /// <param name="checksumSha256">Optional part integrity fingerprint.</param>
        /// <param name="providerPartETag">Optional ETag supplied by the storage provider.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if the part exists and was updated, otherwise false.</returns>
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

        /// <summary>
        /// Removes parts associated with the selected fixture session.
        /// </summary>
        /// <param name="multipartUploadSessionId">Internal ID of the session owning the part.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one matching part was removed, otherwise false.</returns>
        public Task<bool> DeleteBySessionIdAsync(Guid multipartUploadSessionId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(part => part.MultipartUploadSessionId == multipartUploadSessionId) > 0);
        }

        /// <summary>
        /// Removes matching multipart part records from the fixture.
        /// </summary>
        /// <param name="id">Internal record ID to match.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>True if at least one row was removed, otherwise false.</returns>
        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(_items.RemoveAll(part => part.Id == id) > 0);
        }
    }
}
