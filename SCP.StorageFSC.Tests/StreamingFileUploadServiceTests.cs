// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using scp.filestorage.Common;
using scp.filestorage.Data.Dto;
using scp.filestorage.InterfacesService;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.Data.Models;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.Security;
using SCP.StorageFSC.SecurityPermission;
using SCP.StorageFSC.Services;
using System.Text;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises early authorization and admission, full-body validation, and release of staged resources for streaming uploads.
/// </summary>
public sealed class StreamingFileUploadServiceTests : IDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-http-upload-tests", Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Verifies that a full upload direction rejects the request before consuming its body or calling storage.
    /// </summary>
    [Fact]
    public async Task UploadAsync_OccupiedSlotRejectsBeforeBodyConsumptionOrStorage()
    {
        await using var limiter = NewLimiter();
        await using var active = await limiter.AcquireUploadSlotAsync(TestContext.Current.CancellationToken);
        var (request, body) = Request(FileSection("hello"));
        var files = new CapturingFiles(() => body.EndOfStream);
        var service = Create(files, new Parts(), limiter);

        await Assert.ThrowsAsync<TransferLimitExceededException>(() => service.UploadAsync(request, TestContext.Current.CancellationToken));

        Assert.Equal(0, body.ReadCalls);
        Assert.Empty(files.Entries);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that invalid multipart headers are rejected before taking an upload slot.
    /// </summary>
    [Fact]
    public async Task UploadAsync_InvalidHeadersRejectBeforeAdmission()
    {
        await using var limiter = NewLimiter();
        await using var active = await limiter.AcquireUploadSlotAsync(TestContext.Current.CancellationToken);
        var (request, body) = Request(FileSection("hello"));
        request.ContentType = "application/octet-stream";
        var files = new CapturingFiles(() => body.EndOfStream);

        var exception = await Assert.ThrowsAsync<StreamingMultipartException>(() => Create(files, new Parts(), limiter)
            .UploadAsync(request, TestContext.Current.CancellationToken));

        Assert.Equal(400, exception.StatusCode);
        Assert.Equal(0, body.ReadCalls);
        Assert.Equal(0, limiter.GetSnapshot().Upload.Rejected);
        Assert.Empty(files.Entries);
    }

    /// <summary>
    /// Verifies that trailing metadata is used only after the remaining form has passed validation.
    /// </summary>
    [Fact]
    public async Task UploadAsync_MetadataAfterFileIsSavedOnlyAfterCompleteBodyValidation()
    {
        await using var limiter = NewLimiter();
        var (request, body) = Request(FileSection("hello") + Field("category", "documents") + Field("externalKey", "document-7"));
        var files = new CapturingFiles(() => body.EndOfStream);

        var result = await Create(files, new Parts(), limiter).UploadAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        var entry = Assert.Single(files.Entries);
        Assert.True(entry.CompleteBodyValidated);
        Assert.Equal("hello", entry.Content);
        Assert.Equal("documents", entry.Category);
        Assert.Equal("document-7", entry.ExternalKey);
        Assert.Same(body, request.Body);
        Assert.Equal(0, limiter.GetSnapshot().Upload.ActiveTransfers);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that a malformed multipart suffix blocks persistence of the already staged file.
    /// </summary>
    [Fact]
    public async Task UploadAsync_MalformedTrailerNeverReachesStorage()
    {
        await using var limiter = NewLimiter();
        var (request, body) = Request(FileSection("hello"), epilogue: "unvalidated-content\r\n--boundary--\r\n");
        var files = new CapturingFiles(() => body.EndOfStream);

        await Assert.ThrowsAsync<StreamingMultipartException>(() => Create(files, new Parts(), limiter)
            .UploadAsync(request, TestContext.Current.CancellationToken));

        Assert.Empty(files.Entries);
        Assert.Equal(0, limiter.GetSnapshot().Upload.ActiveTransfers);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that cancellation during parsing removes the staged file and returns the transfer slot.
    /// </summary>
    [Fact]
    public async Task UploadAsync_CancelledParsingReleasesSlotAndTemporaryFile()
    {
        await using var limiter = NewLimiter();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var (request, body) = Request(FileSection(new string('x', 30000)), cancellation: cancellation);
        var files = new CapturingFiles(() => body.EndOfStream);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Create(files, new Parts(), limiter).UploadAsync(request, cancellation.Token));

        Assert.Empty(files.Entries);
        Assert.Same(body, request.Body);
        AssertNoArtifacts();
        await using var next = await limiter.AcquireUploadSlotAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, limiter.GetSnapshot().Upload.ActiveTransfers);
    }

    /// <summary>
    /// Verifies that another tenant's route is rejected before admitting the transfer or reading its request body.
    /// </summary>
    [Fact]
    public async Task UploadPartAsync_OtherTenantRouteRejectsBeforeAdmissionOrBodyConsumption()
    {
        await using var limiter = NewLimiter();
        await using var active = await limiter.AcquireUploadSlotAsync(TestContext.Current.CancellationToken);
        var (request, body) = Request(FileSection("hello"));
        var files = new CapturingFiles(() => body.EndOfStream);
        var parts = new Parts { RejectOwnership = true };

        await Assert.ThrowsAsync<TenantAccessDeniedException>(() => Create(files, parts, limiter).UploadPartAsync(
            request, Guid.CreateVersion7(), 1, TestContext.Current.CancellationToken));

        Assert.Equal(0, body.ReadCalls);
        Assert.Equal(0, parts.StoredParts);
        Assert.Equal(0, limiter.GetSnapshot().Upload.Rejected);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that part identity inconsistent with the route prevents storage.
    /// </summary>
    [Fact]
    public async Task UploadPartAsync_FormIdentityMismatchNeverStoresPart()
    {
        await using var limiter = NewLimiter();
        var (request, body) = Request(FileSection("hello") + Field("partNumber", "2"));
        var parts = new Parts();
        await Assert.ThrowsAsync<ArgumentException>(() => Create(new CapturingFiles(() => body.EndOfStream), parts, limiter)
            .UploadPartAsync(request, Guid.CreateVersion7(), 1, TestContext.Current.CancellationToken));
        Assert.Equal(0, parts.StoredParts);
        Assert.Equal(0, limiter.GetSnapshot().Upload.ActiveTransfers);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Creates the streaming upload service with controllable storage backends, request admission, and temporary paths.
    /// </summary>
    /// <param name="files">Backend that receives validated file uploads.</param>
    /// <param name="parts">Backend that receives validated multipart parts.</param>
    /// <param name="limiter">Limiter used to acquire upload admission.</param>
    /// <returns>Upload service ready to receive fixture HTTP requests.</returns>
    private StreamingFileUploadService Create(IFileStorageService files, IFileStorageMultipartService parts, FileTransferLimiter limiter) =>
        new(files, parts, new Authorization(), limiter, new SystemSettingsRuntimeOptions(), new ApplicationPaths
        {
            BasePath = _root, DataPath = Path.Combine(_root, "data"), LogsPath = Path.Combine(_root, "logs"), TempPath = Path.Combine(_root, "temp")
        });

    /// <summary>
    /// Creates a one-slot limiter so upload admission can be occupied deliberately.
    /// </summary>
    /// <returns>Limiter for the current test, owned by the caller.</returns>
    private static FileTransferLimiter NewLimiter() => new(1, 1, 1024L * 1024 * 1024, 1024L * 1024 * 1024);
    /// <summary>
    /// Builds a metadata section using the test request's multipart delimiter.
    /// </summary>
    /// <param name="name">Name of the form-data field.</param>
    /// <param name="value">Text supplied as the field value.</param>
    /// <returns>Encoded form section as text, including its leading delimiter.</returns>
    private static string Field(string name, string value) => $"--boundary\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n";
    /// <summary>
    /// Builds the file section for a plain text upload with the fixture filename.
    /// </summary>
    /// <param name="content">Text carried as file content.</param>
    /// <returns>Multipart file section using the fixture boundary.</returns>
    private static string FileSection(string content) => $"--boundary\r\nContent-Disposition: form-data; name=\"file\"; filename=\"document.txt\"\r\nContent-Type: text/plain\r\n\r\n{content}\r\n";

    /// <summary>
    /// Builds an HTTP form upload backed by an observable body stream.
    /// </summary>
    /// <param name="sections">Encoded multipart sections to send before the closing delimiter.</param>
    /// <param name="epilogue">Optional text following the closing delimiter.</param>
    /// <param name="cancellation">Optional source that the body can cancel during a read.</param>
    /// <returns>Request and its body stream for read-count and completion assertions.</returns>
    private static (HttpRequest Request, ObservedBody Body) Request(string sections, string epilogue = "", CancellationTokenSource? cancellation = null)
    {
        var request = new DefaultHttpContext().Request;
        request.ContentType = "multipart/form-data; boundary=boundary";
        var body = new ObservedBody(Encoding.UTF8.GetBytes(sections + "--boundary--\r\n" + epilogue), cancellation);
        request.Body = body;
        return (request, body);
    }

    /// <summary>
    /// Asserts that the fixture's temporary directory contains no staged files.
    /// </summary>
    private void AssertNoArtifacts()
    {
        if (Directory.Exists(_root))
            Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    /// <summary>
    /// Removes the temporary directory and any content created by the test.
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    /// <summary>
    /// Tracks incoming body consumption and can interrupt streaming to test cancellation cleanup.
    /// </summary>
    /// <param name="content">Encoded HTTP request body.</param>
    /// <param name="cancellation">Optional cancellation source triggered by the test stream.</param>
    private sealed class ObservedBody(byte[] content, CancellationTokenSource? cancellation) : MemoryStream(content)
    {
        /// <summary>
        /// Gets the number of read attempts on the HTTP body.
        /// </summary>
        public int ReadCalls { get; private set; }
        /// <summary>
        /// Gets whether the HTTP body read reached end of stream.
        /// </summary>
        public bool EndOfStream { get; private set; }
        /// <summary>
        /// Counts body reads, optionally cancels on the third read, and records a synchronously observed end of stream.
        /// </summary>
        /// <param name="buffer">Destination buffer for the bytes read.</param>
        /// <param name="cancellationToken">Token checked before or during the read.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            if (cancellation is not null && ReadCalls == 3)
                cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            var result = base.ReadAsync(buffer[..Math.Min(buffer.Length, 1024)], cancellationToken);
            if (result.IsCompletedSuccessfully && result.Result == 0)
                EndOfStream = true;
            return result;
        }
    }

    /// <summary>
    /// Captures payload and form metadata reaching file storage after streaming validation.
    /// </summary>
    /// <param name="bodyComplete">Callback that reports whether the full body has been validated.</param>
    private sealed class CapturingFiles(Func<bool> bodyComplete) : IFileStorageService
    {
        /// <summary>
        /// Gets the saved payloads and metadata together with the parser completion state at each save.
        /// </summary>
        public List<(string Content, string? Category, string? ExternalKey, bool CompleteBodyValidated)> Entries { get; } = [];
        /// <summary>
        /// Captures the text payload, metadata, and parser completion state supplied to storage.
        /// </summary>
        /// <param name="request">Validated save request received by the fixture.</param>
        /// <param name="cancellationToken">Token forwarded to the content reader.</param>
        /// <returns>Successful result containing the request's file name.</returns>
        public async Task<SaveFileResult> SaveFileAsync(SaveFileRequest request, CancellationToken cancellationToken = default)
        {
            using var reader = new StreamReader(request.Content, leaveOpen: true);
            Entries.Add((await reader.ReadToEndAsync(cancellationToken), request.Category, request.ExternalKey, bodyComplete()));
            return SaveFileResult.Ok(new StoredTenantFileDto { FileName = request.FileName });
        }
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="path">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="fileName">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="contentType">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<StoredFile> StoreTemporaryFileAsync(string path, string fileName, string? contentType, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="fileGuid">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<StoredTenantFileDto?> GetFileInfoAsync(Guid fileGuid, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<IReadOnlyList<StoredTenantFileDto>> GetFilesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="fileGuid">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<SCP.StorageFSC.Data.Dto.FileContentResult?> OpenReadAsync(Guid fileGuid, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="fileGuid">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<bool> DeleteFileAsync(Guid fileGuid, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<int> DeleteOrphanFilesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// Captures stored part requests and can simulate ownership denial before reading the body.
    /// </summary>
    private sealed class Parts : IFileStorageMultipartService
    {
        /// <summary>
        /// Gets or sets whether part validation simulates a tenant ownership denial.
        /// </summary>
        public bool RejectOwnership { get; init; }
        /// <summary>
        /// Gets the number of part requests that reached the storage backend.
        /// </summary>
        public int StoredParts { get; private set; }
        /// <summary>
        /// Reports a fixture limit or rejects part ownership before staging.
        /// </summary>
        /// <param name="uploadId">Public ID of the multipart session.</param>
        /// <param name="partNumber">Part number within the session.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Maximum accepted part size of 1024 bytes.</returns>
        /// <exception cref="TenantAccessDeniedException">When the test configures the part to belong to another tenant.</exception>
        public Task<long> ValidatePartUploadAsync(Guid uploadId, int partNumber, CancellationToken cancellationToken = default) =>
            RejectOwnership ? throw new TenantAccessDeniedException("The upload belongs to another tenant.") : Task.FromResult(1024L);
        /// <summary>
        /// Counts the part submission and echoes its identity.
        /// </summary>
        /// <param name="request">Part request that passed the streaming service checks.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Result with the upload ID and part number from the request.</returns>
        public Task<UploadMultipartPartResultDto> UploadPartAsync(UploadMultipartPartRequestDto request, CancellationToken cancellationToken = default)
        {
            StoredParts++;
            return Task.FromResult(new UploadMultipartPartResultDto { UploadId = request.UploadId, PartNumber = request.PartNumber });
        }
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="request">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<InitMultipartUploadResultDto> InitAsync(InitMultipartUploadRequestDto request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="uploadId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<MultipartUploadStatusDto?> GetStatusAsync(Guid uploadId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="request">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<CompleteMultipartUploadResultDto> CompleteAsync(CompleteMultipartUploadRequestDto request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="uploadId">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller. The fixture rejects the call immediately.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public Task<AbortMultipartUploadResultDto> AbortAsync(Guid uploadId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>
    /// Supplies a writable tenant and rejects permissions outside the streaming upload path.
    /// </summary>
    private sealed class Authorization : ITenantAuthorizationService
    {
        /// <summary>
        /// Supplies a writable actor for the streaming upload fixture.
        /// </summary>
        /// <returns>A writable tenant context with a generated internal ID.</returns>
        public CurrentTenantContext GetRequiredCurrentTenant() => new() { TenantId = Guid.CreateVersion7(), CanWrite = true };
        /// <summary>
        /// Treats the fixture caller as authenticated.
        /// </summary>
        public void DemandAuthenticated() { }
        /// <summary>
        /// Denies the authorization check under the fixture policy.
        /// </summary>
        /// <exception cref="TenantAccessDeniedException">Whenever the application requests this authorization check.</exception>
        public void DemandAdmin() => throw new TenantAccessDeniedException("Administrator access required.");
        /// <summary>
        /// Accepts write access for the fixture and rejects other permissions.
        /// </summary>
        /// <param name="permission">Permission to compare with the permitted write access.</param>
        /// <exception cref="TenantAccessDeniedException">When the permission is anything other than write.</exception>
        public void DemandPermission(TenantPermission permission)
        {
            if (permission != TenantPermission.Write)
                throw new TenantAccessDeniedException("Unexpected permission.");
        }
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
}
