// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using scp.filestorage.Data.Dto;
using scp.filestorage.InterfacesService;
using SCP.StorageFSC.Data.Dto;
using SCP.StorageFSC.InterfacesService;
using SCP.StorageFSC.SecurityPermission;
using System.Globalization;

namespace SCP.StorageFSC.Services;

/// <summary>HTTP protocol orchestration: authorize, validate, admit, parse fully, then commit.</summary>
/// <param name="files">Storage service accepting verified staged files.</param>
/// <param name="multipart">Multipart service that validates and stores staged parts.</param>
/// <param name="authorization">Service enforcing tenant write permission.</param>
/// <param name="limiter">Limiter supplying upload admission and bandwidth grants.</param>
/// <param name="options">Current runtime multipart limits.</param>
/// <param name="paths">Configured paths for HTTP staging.</param>
public sealed class StreamingFileUploadService(
    IFileStorageService files,
    IFileStorageMultipartService multipart,
    ITenantAuthorizationService authorization,
    FileTransferLimiter limiter,
    SystemSettingsRuntimeOptions options,
    ApplicationPaths paths)
{
    /// <summary>Metadata names accepted on a standard streamed file upload.</summary>
    private static readonly HashSet<string> FileFields = new(StringComparer.OrdinalIgnoreCase) { "category", "externalKey" };
    /// <summary>Metadata names accepted for a streamed multipart upload part.</summary>
    private static readonly HashSet<string> PartFields = new(StringComparer.OrdinalIgnoreCase) { "uploadId", "partNumber", "partChecksumSha256" };

    /// <summary>Authorizes the request, reserves upload admission, and commits the fully parsed staged file.</summary>
    /// <param name="request">HTTP request carrying the multipart form.</param>
    /// <param name="cancellationToken">Token used to cancel admission, parsing, and storage work.</param>
    /// <returns>Result of saving the file and associated metadata.</returns>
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

    /// <summary>Authorizes and stages one multipart part before committing it. Route and body identities must agree when both are supplied.</summary>
    /// <param name="request">HTTP multipart request carrying the part and optional metadata.</param>
    /// <param name="routeUploadId">Upload identifier supplied by the route, or null to use form metadata.</param>
    /// <param name="routePartNumber">Part number supplied by the route, or null to use form metadata.</param>
    /// <param name="cancellationToken">Token used to cancel admission, parsing, and part storage.</param>
    /// <returns>Result describing the staged part committed to the multipart session.</returns>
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

    /// <summary>Meters the input body during multipart parsing and restores the original stream afterward.</summary>
    /// <param name="request">HTTP request whose body is read.</param>
    /// <param name="maximum">Maximum permitted staged file payload in bytes.</param>
    /// <param name="fields">Metadata field names recognized for this upload type.</param>
    /// <param name="ct">Token used to cancel request reads and staging.</param>
    /// <returns>Parsed metadata and the temporary file for the caller to dispose.</returns>
    private async Task<StreamingMultipartFile> ParseAsync(HttpRequest request, long maximum, IReadOnlySet<string> fields, CancellationToken ct)
    {
        var original = request.Body;
        request.Body = new TransferRequestBodyStream(original, limiter, request.ContentLength);
        try { return await new StreamingMultipartReader(Path.Combine(paths.TempPath, "http-staging")).ReadAsync(request, maximum, fields, ct); }
        finally { request.Body = original; }
    }

    /// <summary>Rejects invalid multipart content types or excessive declared lengths before consuming the request body.</summary>
    /// <param name="request">HTTP request whose content type and length are checked.</param>
    /// <param name="maximum">Maximum permitted staged file payload in bytes, excluding multipart framing allowance.</param>
    private static void ValidateHeaders(HttpRequest request, long maximum)
    {
        // Validate content type/boundary before acquiring scarce capacity, without consuming body.
        StreamingMultipartReader.ValidateContentType(request.ContentType);
        if (request.ContentLength > maximum + 1024 * 1024)
            throw new BadHttpRequestException("The upload request exceeds its maximum size.", StatusCodes.Status413PayloadTooLarge);
    }

    /// <summary>Opens the staged artifact for asynchronous sequential reading while allowing deletion.</summary>
    /// <param name="path">Path to the staged file.</param>
    /// <returns>Read stream owned by the caller.</returns>
    private static FileStream OpenStaged(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
    /// <summary>Requires a nonempty multipart upload identifier in the submitted text.</summary>
    /// <param name="value">Form field containing the upload identifier.</param>
    /// <returns>Parsed nonempty upload identifier.</returns>
    private static Guid ParseUploadId(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty ? id : throw new ArgumentException("A valid uploadId is required.");
    /// <summary>Requires a positive decimal part number from form metadata.</summary>
    /// <param name="value">Form field containing the part number.</param>
    /// <returns>Parsed positive part number.</returns>
    private static int ParsePartNumber(string? value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : throw new ArgumentException("A positive partNumber is required.");
    /// <summary>Records an upload outcome if admission supplied a concrete transfer lease.</summary>
    /// <param name="slot">Acquired upload admission slot.</param>
    /// <param name="outcome">Outcome to report when the slot is released.</param>
    private static void SetOutcome(IAsyncDisposable slot, TransferOutcome outcome) { if (slot is TransferLease lease) lease.SetOutcome(outcome); }
}
