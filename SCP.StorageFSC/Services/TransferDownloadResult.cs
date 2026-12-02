using Microsoft.AspNetCore.Mvc;
using StorageContent = SCP.StorageFSC.Data.Dto.FileContentResult;

namespace SCP.StorageFSC.Services;

/// <summary>Holds admission until the response ends and budgets actual response writes.</summary>
internal sealed class TransferDownloadResult(StorageContent content, FileTransferLimiter limiter) : IActionResult
{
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

internal sealed class TransferResponseBodyStream(Stream inner, FileTransferLimiter limiter) : Stream
{
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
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
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
