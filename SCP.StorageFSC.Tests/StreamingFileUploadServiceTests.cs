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

public sealed class StreamingFileUploadServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-http-upload-tests", Guid.NewGuid().ToString("N"));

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

    private StreamingFileUploadService Create(IFileStorageService files, IFileStorageMultipartService parts, FileTransferLimiter limiter) =>
        new(files, parts, new Authorization(), limiter, new SystemSettingsRuntimeOptions(), new ApplicationPaths
        {
            BasePath = _root, DataPath = Path.Combine(_root, "data"), LogsPath = Path.Combine(_root, "logs"), TempPath = Path.Combine(_root, "temp")
        });

    private static FileTransferLimiter NewLimiter() => new(1, 1, 1024L * 1024 * 1024, 1024L * 1024 * 1024);
    private static string Field(string name, string value) => $"--boundary\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n";
    private static string FileSection(string content) => $"--boundary\r\nContent-Disposition: form-data; name=\"file\"; filename=\"document.txt\"\r\nContent-Type: text/plain\r\n\r\n{content}\r\n";

    private static (HttpRequest Request, ObservedBody Body) Request(string sections, string epilogue = "", CancellationTokenSource? cancellation = null)
    {
        var request = new DefaultHttpContext().Request;
        request.ContentType = "multipart/form-data; boundary=boundary";
        var body = new ObservedBody(Encoding.UTF8.GetBytes(sections + "--boundary--\r\n" + epilogue), cancellation);
        request.Body = body;
        return (request, body);
    }

    private void AssertNoArtifacts()
    {
        if (Directory.Exists(_root))
            Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private sealed class ObservedBody(byte[] content, CancellationTokenSource? cancellation) : MemoryStream(content)
    {
        public int ReadCalls { get; private set; }
        public bool EndOfStream { get; private set; }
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

    private sealed class CapturingFiles(Func<bool> bodyComplete) : IFileStorageService
    {
        public List<(string Content, string? Category, string? ExternalKey, bool CompleteBodyValidated)> Entries { get; } = [];
        public async Task<SaveFileResult> SaveFileAsync(SaveFileRequest request, CancellationToken cancellationToken = default)
        {
            using var reader = new StreamReader(request.Content, leaveOpen: true);
            Entries.Add((await reader.ReadToEndAsync(cancellationToken), request.Category, request.ExternalKey, bodyComplete()));
            return SaveFileResult.Ok(new StoredTenantFileDto { FileName = request.FileName });
        }
        public Task<StoredFile> StoreTemporaryFileAsync(string path, string fileName, string? contentType, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<StoredTenantFileDto?> GetFileInfoAsync(Guid fileGuid, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoredTenantFileDto>> GetFilesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<SCP.StorageFSC.Data.Dto.FileContentResult?> OpenReadAsync(Guid fileGuid, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> DeleteFileAsync(Guid fileGuid, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> DeleteOrphanFilesAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Parts : IFileStorageMultipartService
    {
        public bool RejectOwnership { get; init; }
        public int StoredParts { get; private set; }
        public Task<long> ValidatePartUploadAsync(Guid uploadId, int partNumber, CancellationToken cancellationToken = default) =>
            RejectOwnership ? throw new TenantAccessDeniedException("The upload belongs to another tenant.") : Task.FromResult(1024L);
        public Task<UploadMultipartPartResultDto> UploadPartAsync(UploadMultipartPartRequestDto request, CancellationToken cancellationToken = default)
        {
            StoredParts++;
            return Task.FromResult(new UploadMultipartPartResultDto { UploadId = request.UploadId, PartNumber = request.PartNumber });
        }
        public Task<InitMultipartUploadResultDto> InitAsync(InitMultipartUploadRequestDto request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<MultipartUploadStatusDto?> GetStatusAsync(Guid uploadId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CompleteMultipartUploadResultDto> CompleteAsync(CompleteMultipartUploadRequestDto request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AbortMultipartUploadResultDto> AbortAsync(Guid uploadId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Authorization : ITenantAuthorizationService
    {
        public CurrentTenantContext GetRequiredCurrentTenant() => new() { TenantId = Guid.CreateVersion7(), CanWrite = true };
        public void DemandAuthenticated() { }
        public void DemandAdmin() => throw new TenantAccessDeniedException("Administrator access required.");
        public void DemandPermission(TenantPermission permission)
        {
            if (permission != TenantPermission.Write)
                throw new TenantAccessDeniedException("Unexpected permission.");
        }
        public Task DemandAdminOrSameTenantAsync(Guid tenantId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DemandAdminOrSameTenantGuidAsync(Guid tenantGuid, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
