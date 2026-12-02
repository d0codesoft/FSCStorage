using scp.filestorage.Common;
using scp.filestorage.Data.Dto;
using scp.filestorage.InterfacesService;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.SecurityPermission;
using System.Globalization;

namespace SCP.StorageFSC.Services;

/// <summary>HTTP protocol orchestration: authorize, validate, admit, parse fully, then commit.</summary>
public sealed class StreamingFileUploadService(
    IFileStorageService files,
    IFileStorageMultipartService multipart,
    ITenantAuthorizationService authorization,
    FileTransferLimiter limiter,
    SystemSettingsRuntimeOptions options,
    ApplicationPaths paths)
{
    private static readonly HashSet<string> FileFields = new(StringComparer.OrdinalIgnoreCase) { "category", "externalKey" };
    private static readonly HashSet<string> PartFields = new(StringComparer.OrdinalIgnoreCase) { "uploadId", "partNumber", "partChecksumSha256" };

    public async Task<SaveFileResult> UploadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        authorization.DemandPermission(TenantPermission.Write);
        ValidateHeaders(request, FileUploadLimits.SingleFileBytes);
        await using var slot = await limiter.AcquireUploadSlotAsync(cancellationToken);
        try
        {
            await using var staged = await ParseAsync(request, FileUploadLimits.SingleFileBytes, FileFields, cancellationToken);
            await using var input = OpenStaged(staged.TemporaryPath);
            var result = await files.SaveFileAsync(new SaveFileRequest
            {
                FileName = staged.FileName, ContentType = staged.ContentType, Content = input,
                Category = staged.Fields.GetValueOrDefault("category"), ExternalKey = staged.Fields.GetValueOrDefault("externalKey"),
                IsHttpTransferControlled = true, TrustedStagedFile = staged.Artifact
            }, cancellationToken);
            if (!result.Success && slot is TransferLease lease) lease.SetOutcome(TransferOutcome.Failed);
            return result;
        }
        catch (OperationCanceledException) { SetOutcome(slot, TransferOutcome.Cancelled); throw; }
        catch { SetOutcome(slot, TransferOutcome.Failed); throw; }
    }

    public async Task<UploadMultipartPartResultDto> UploadPartAsync(HttpRequest request, Guid? routeUploadId, int? routePartNumber, CancellationToken cancellationToken)
    {
        authorization.DemandPermission(TenantPermission.Write);
        var maximum = options.Multipart.MaxPartSizeBytes;
        ValidateHeaders(request, maximum);
        // Route identity allows ownership/session validation without reading the body. Legacy
        // identity can follow the file, so it is checked after bounded parsing and before commit.
        if (routeUploadId.HasValue && routePartNumber.HasValue)
            maximum = await multipart.ValidatePartUploadAsync(routeUploadId.Value, routePartNumber.Value, cancellationToken);
        await using var slot = await limiter.AcquireUploadSlotAsync(cancellationToken);
        try
        {
            await using var staged = await ParseAsync(request, maximum, PartFields, cancellationToken);
            var uploadId = routeUploadId ?? ParseUploadId(staged.Fields.GetValueOrDefault("uploadId"));
            var partNumber = routePartNumber ?? ParsePartNumber(staged.Fields.GetValueOrDefault("partNumber"));
            if (staged.Fields.TryGetValue("uploadId", out var fieldId) && ParseUploadId(fieldId) != uploadId ||
                staged.Fields.TryGetValue("partNumber", out var fieldPart) && ParsePartNumber(fieldPart) != partNumber)
                throw new ArgumentException("Route and form part identity must match.");
            await using var input = OpenStaged(staged.TemporaryPath);
            return await multipart.UploadPartAsync(new UploadMultipartPartRequestDto
            {
                UploadId = uploadId, PartNumber = partNumber, Content = input, ContentLength = staged.FileSize,
                ContentType = staged.ContentType, PartChecksumSha256 = staged.Fields.GetValueOrDefault("partChecksumSha256"),
                IsHttpTransferControlled = true, TrustedStagedFile = staged.Artifact
            }, cancellationToken);
        }
        catch (OperationCanceledException) { SetOutcome(slot, TransferOutcome.Cancelled); throw; }
        catch { SetOutcome(slot, TransferOutcome.Failed); throw; }
    }

    private async Task<StreamingMultipartFile> ParseAsync(HttpRequest request, long maximum, IReadOnlySet<string> fields, CancellationToken ct)
    {
        var original = request.Body;
        request.Body = new TransferRequestBodyStream(original, limiter, request.ContentLength);
        try { return await new StreamingMultipartReader(Path.Combine(paths.TempPath, "http-staging")).ReadAsync(request, maximum, fields, ct); }
        finally { request.Body = original; }
    }

    private static void ValidateHeaders(HttpRequest request, long maximum)
    {
        // Validate content type/boundary before acquiring scarce capacity, without consuming body.
        StreamingMultipartReader.ValidateContentType(request.ContentType);
        if (request.ContentLength > maximum + 1024 * 1024)
            throw new BadHttpRequestException("The upload request exceeds its maximum size.", StatusCodes.Status413PayloadTooLarge);
    }

    private static FileStream OpenStaged(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
    private static Guid ParseUploadId(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ArgumentException("A valid uploadId is required.");
    private static int ParsePartNumber(string? value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : throw new ArgumentException("A positive partNumber is required.");
    private static void SetOutcome(IAsyncDisposable slot, TransferOutcome outcome) { if (slot is TransferLease lease) lease.SetOutcome(outcome); }
}
