// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Mvc;
using StorageContent = SCP.StorageFSC.Data.Dto.FileContentResult;

namespace SCP.StorageFSC.Services;

/// <summary>Holds admission until the response ends and budgets actual response writes.</summary>
/// <param name="content">Owned file content and response metadata.</param>
/// <param name="limiter">Limiter supplying download admission and byte grants.</param>
internal sealed class TransferDownloadResult(StorageContent content, FileTransferLimiter limiter) : IActionResult
{
    /// <summary>Acquires download admission and streams the file through the metered response body. Restores the original response stream afterward.</summary>
    /// <param name="context">MVC context carrying the HTTP response and request cancellation token.</param>
    public async Task ExecuteResultAsync(ActionContext context)
    {
        await using var ownedContent = content;
        var cancellationToken = context.HttpContext.RequestAborted;
        await using var slot = await limiter.AcquireDownloadSlotAsync(cancellationToken);
        var response = context.HttpContext.Response;
        var originalBody = response.Body;
        response.Body = new TransferResponseBodyStream(originalBody, limiter);
        // A FileStreamResult copies through Body; PhysicalFileResult/SendFile must not bypass it.
        // Range support remains the existing default (disabled).
        try
        {
            await new FileStreamResult(content.Content, content.File.ContentType ?? "application/octet-stream")
            {
                FileDownloadName = content.File.FileName,
                EnableRangeProcessing = false
            }.ExecuteResultAsync(context);
            await response.Body.FlushAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (slot is TransferLease lease) lease.SetOutcome(TransferOutcome.Cancelled);
            throw;
        }
        catch
        {
            if (slot is TransferLease lease) lease.SetOutcome(TransferOutcome.Failed);
            throw;
        }
        finally { response.Body = originalBody; }
    }
}

/// <summary>Reserves shared download bandwidth before passing each response write to the server stream.</summary>
/// <param name="inner">Underlying HTTP response body.</param>
/// <param name="limiter">Limiter supplying reservations for actual response writes.</param>
internal sealed class TransferResponseBodyStream(Stream inner, FileTransferLimiter limiter) : Stream
{
    /// <summary>Gets false because the response wrapper only writes.</summary>
    public override bool CanRead => false;
    /// <summary>Gets false because the response wrapper does not support seeking.</summary>
    public override bool CanSeek => false;
    /// <summary>Gets true because the wrapper forwards response writes.</summary>
    public override bool CanWrite => true;
    /// <summary>Gets the length, which the streaming wrapper does not expose.</summary>
    public override long Length => throw new NotSupportedException();
    /// <summary>Gets or sets the position, an operation this streaming wrapper does not support.</summary>
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    /// <summary>Flushes the underlying HTTP response body.</summary>
    public override void Flush() => inner.Flush();
    /// <summary>Asynchronously flushes the underlying HTTP response body.</summary>
    /// <param name="cancellationToken">Token used to cancel the flush.</param>
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
    /// <summary>Synchronously forwards an array segment through the download budget.</summary>
    /// <param name="buffer">Array containing the response bytes.</param>
    /// <param name="offset">Starting offset in the source array.</param>
    /// <param name="count">Number of bytes to write.</param>
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    /// <summary>Asynchronously forwards an array segment through the download budget.</summary>
    /// <param name="buffer">Array containing the response bytes.</param>
    /// <param name="offset">Starting offset in the source array.</param>
    /// <param name="count">Number of bytes to write.</param>
    /// <param name="cancellationToken">Token used to cancel reservations and writes.</param>
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    /// <summary>Writes the response data in reserved chunks and records successful bytes against each grant.</summary>
    /// <param name="buffer">Response body bytes to send.</param>
    /// <param name="cancellationToken">Token used to cancel reservations and writes.</param>
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        while (!buffer.IsEmpty)
        {
            using var grant = await limiter.ReserveDownloadAsync(Math.Min(buffer.Length, 64 * 1024), cancellationToken);
            await inner.WriteAsync(buffer[..grant.GrantedBytes], cancellationToken);
            grant.Complete(grant.GrantedBytes);
            buffer = buffer[grant.GrantedBytes..];
        }
    }
    /// <summary>Rejects attempts to read from the response wrapper.</summary>
    /// <param name="buffer">Destination array supplied by the caller.</param>
    /// <param name="offset">Starting offset in the destination array.</param>
    /// <param name="count">Requested number of bytes.</param>
    /// <returns>No value because reading is unsupported.</returns>
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    /// <summary>Rejects seeking in the streamed response body.</summary>
    /// <param name="offset">Requested byte displacement.</param>
    /// <param name="origin">Reference point for the displacement.</param>
    /// <returns>No value because seeking is unsupported.</returns>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <summary>Rejects attempts to change the streamed response body length.</summary>
    /// <param name="value">Requested new length in bytes.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
}
