// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises bandwidth reservations, download lease release, and metrics for writing response bodies.
/// </summary>
public sealed class TransferResponseBodyStreamTests
{
    /// <summary>
    /// Verifies that response writes wait for a grant and that only written bytes count as transferred.
    /// </summary>
    [Fact]
    public async Task Write_WaitsBeforeTouchingResponseAndCountsOnlySuccessfulBodyBytes()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(1, 1, 100, 100, clock);
        using var initial = await limiter.ReserveDownloadAsync(10, TestContext.Current.CancellationToken);
        initial.Dispose();
        using var response = new MemoryStream();
        var stream = new TransferResponseBodyStream(response, limiter);
        var pending = stream.WriteAsync(new byte[10], TestContext.Current.CancellationToken).AsTask();
        Assert.Equal(0, response.Length);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        await pending;
        Assert.Equal(10, response.Length);
        Assert.Equal(10, limiter.GetSnapshot().Download.ConsumedBytes);
        Assert.Equal(0, limiter.GetSnapshot().Download.OutstandingReservations);
    }

    /// <summary>
    /// Verifies that canceling a waiting write leaves no response content or queued byte request.
    /// </summary>
    [Fact]
    public async Task CancelledWrite_DoesNotProduceBodyOrLeakWaiter()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(1, 1, 100, 100, clock);
        using var initial = await limiter.ReserveDownloadAsync(10, TestContext.Current.CancellationToken);
        using var response = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        var pending = new TransferResponseBodyStream(response, limiter).WriteAsync(new byte[10], cancellation.Token).AsTask();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(0, response.Length);
        Assert.Equal(0, limiter.GetSnapshot().Download.WaitingOperations);
    }

    /// <summary>
    /// Verifies that denied download admission sends no file response headers and closes the preopened file.
    /// </summary>
    [Fact]
    public async Task DownloadRejection_PrecedesHeadersAndClosesOpenedFile()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 100, 100);
        await using var occupied = await limiter.AcquireDownloadSlotAsync(TestContext.Current.CancellationToken);
        var file = new MemoryStream(new byte[10]);
        var content = new SCP.StorageFSC.Data.Dto.FileContentResult { Content = file };
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var action = new ActionContext(context, new(), new());
        await Assert.ThrowsAsync<TransferLimitExceededException>(() => new TransferDownloadResult(content, limiter).ExecuteResultAsync(action));
        Assert.Empty(context.Response.Headers);
        Assert.Equal(0, context.Response.Body.Length);
        Assert.False(file.CanRead);
        Assert.Equal(1, limiter.GetSnapshot().Download.ActiveTransfers);
    }

    /// <summary>
    /// Verifies that a failed response write settles the byte grant and leaves no reservation outstanding.
    /// </summary>
    [Fact]
    public async Task FailedResponseWrite_ChargesReservationAndLeavesNoOutstandingGrant()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        var stream = new TransferResponseBodyStream(new FailingResponse(), limiter);
        await Assert.ThrowsAsync<IOException>(async () => await stream.WriteAsync(new byte[17], TestContext.Current.CancellationToken));
        var snapshot = limiter.GetSnapshot().Download;
        Assert.Equal(17, snapshot.GrantedBytes);
        Assert.Equal(0, snapshot.ConsumedBytes);
        Assert.Equal(17, snapshot.UnusedChargedBytes);
        Assert.Equal(0, snapshot.OutstandingReservations);
    }

    /// <summary>
    /// Simulates an exception when the response body is written.
    /// </summary>
    private sealed class FailingResponse : MemoryStream
    {
        /// <summary>
        /// Fails the response-body write to simulate a transport failure.
        /// </summary>
        /// <param name="buffer">Response bytes supplied by the caller and discarded by the failing stream.</param>
        /// <param name="cancellationToken">Token supplied by the caller and unused by the failing stream.</param>
        /// <exception cref="IOException">Reported by the returned operation for every write.</exception>
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new IOException("Simulated transport failure."));
    }
}
