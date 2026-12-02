// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises read reservations and lease outcomes for download streams across sync and async APIs.
/// </summary>
public sealed class RateLimitedReadStreamTests
{
    /// <summary>
    /// Gets the xUnit cancellation token for the current test case.
    /// </summary>
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Verifies that an underlying read is delayed until bandwidth is available.
    /// </summary>
    [Fact]
    public async Task Read_WaitsForBudgetBeforeTouchingInnerStream()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(1, 1, 100, 100, clock);
        using var initial = await limiter.ReserveDownloadAsync(10, Token);
        var inner = new ObservedStream(100);
        await using var stream = new RateLimitedReadStream(inner, limiter, await limiter.AcquireDownloadSlotAsync(Token));
        var pending = stream.ReadAsync(new byte[100], Token).AsTask();
        Assert.Equal(0, inner.ReadCalls);
        clock.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(10, await pending);
        Assert.Equal(1, inner.ReadCalls);
        Assert.Equal(10, limiter.GetSnapshot().Download.ConsumedBytes);
    }

    /// <summary>
    /// Verifies that the known remaining download length caps the final reservation and avoids charging for end of stream.
    /// </summary>
    [Fact]
    public async Task Read_KnownLength_DoesNotOverchargeFinalBlockOrEof()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(1, 1, 1000000, 1000000, clock);
        await using var stream = new RateLimitedReadStream(new MemoryStream(new byte[17]), limiter, await limiter.AcquireDownloadSlotAsync(Token));
        Assert.Equal(17, await stream.ReadAsync(new byte[65536], Token));
        Assert.Equal(0, await stream.ReadAsync(new byte[65536], Token));
        Assert.Equal(17, limiter.GetSnapshot().Download.GrantedBytes);
        Assert.Equal(0, limiter.GetSnapshot().Download.UnusedChargedBytes);
    }

    /// <summary>
    /// Verifies that short or empty reads settle the reservation without returning unused credit.
    /// </summary>
    /// <param name="actualRead">Number of bytes returned by the underlying stream.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task PartialOrEofRead_ClosesReservationWithoutRefund(int actualRead)
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000, clock);
        await using var stream = new RateLimitedReadStream(new ObservedStream(actualRead), limiter, await limiter.AcquireDownloadSlotAsync(Token));
        Assert.Equal(actualRead, await stream.ReadAsync(new byte[100], Token));
        Assert.Equal(100, limiter.GetSnapshot().Download.GrantedBytes);
        Assert.Equal(actualRead, limiter.GetSnapshot().Download.ConsumedBytes);
        Assert.Equal(100 - actualRead, limiter.GetSnapshot().Download.UnusedChargedBytes);
        Assert.Equal(0, limiter.GetSnapshot().Download.OutstandingReservations);
    }

    /// <summary>
    /// Verifies that an underlying read error settles the grant and releases the transfer slot with a failure outcome.
    /// </summary>
    [Fact]
    public async Task FailedRead_ChargesGrantAndReleasesLeaseWithFailure()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000, clock);
        var stream = new RateLimitedReadStream(new ObservedStream(0, readFailure: true), limiter, await limiter.AcquireDownloadSlotAsync(Token));
        await Assert.ThrowsAsync<IOException>(async () => { _ = await stream.ReadAsync(new byte[100], Token); });
        await stream.DisposeAsync();
        Assert.Equal(100, limiter.GetSnapshot().Download.UnusedChargedBytes);
        Assert.Equal(0, limiter.GetSnapshot().Download.ActiveTransfers);
        Assert.Equal(1, limiter.GetSnapshot().Download.Failed);
    }

    /// <summary>
    /// Verifies that cancellation while waiting for bytes leaves the source unread and records a canceled transfer.
    /// </summary>
    [Fact]
    public async Task CancelledWait_DoesNotReadAndLeaseRecordsCancellation()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000, clock);
        using var initial = await limiter.ReserveDownloadAsync(100, Token);
        var inner = new ObservedStream(100);
        var stream = new RateLimitedReadStream(inner, limiter, await limiter.AcquireDownloadSlotAsync(Token));
        using var cancellation = new CancellationTokenSource();
        var pending = stream.ReadAsync(new byte[100], cancellation.Token).AsTask();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending);
        await stream.DisposeAsync();
        Assert.Equal(0, inner.ReadCalls);
        Assert.Equal(0, limiter.GetSnapshot().Download.ActiveTransfers);
        Assert.Equal(1, limiter.GetSnapshot().Download.Cancelled);
    }

    /// <summary>
    /// Verifies that an exception during source disposal does not prevent the transfer slot from being released once.
    /// </summary>
    [Fact]
    public async Task ThrowingInnerDisposal_StillReleasesLeaseExactlyOnce()
    {
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000);
        var stream = new RateLimitedReadStream(new ObservedStream(0, disposalFailure: true), limiter, await limiter.AcquireDownloadSlotAsync(Token));
        await Assert.ThrowsAsync<IOException>(async () => await stream.DisposeAsync());
        stream.Dispose();
        Assert.Equal(0, limiter.GetSnapshot().Download.ActiveTransfers);
        Assert.Equal(1, limiter.GetSnapshot().Download.Failed);
    }

    /// <summary>
    /// Verifies that synchronous and array-based read overloads draw from the common bandwidth budget.
    /// </summary>
    [Fact]
    public async Task SyncAndArrayReadApis_UseSameBudget()
    {
        var clock = new ManualTransferTimeProvider();
        await using var limiter = new FileTransferLimiter(1, 1, 1000, 1000, clock);
        await using var stream = new RateLimitedReadStream(new MemoryStream(new byte[100]), limiter, await limiter.AcquireDownloadSlotAsync(Token));
        var buffer = new byte[50];
        Assert.Equal(10, stream.Read(buffer, 0, 10));
        Assert.Equal(10, stream.Read(buffer.AsSpan(0, 10)));
        Assert.Equal(10, await stream.ReadAsync(buffer, 0, 10, Token));
        Assert.Equal(30, limiter.GetSnapshot().Download.ConsumedBytes);
        Assert.Equal(30, limiter.GetSnapshot().Download.GrantedBytes);
    }

    /// <summary>
    /// Tracks read calls and supplies controlled read and disposal outcomes to the download wrapper.
    /// </summary>
    /// <param name="actualRead">Number of bytes produced by a successful read.</param>
    /// <param name="readFailure">Whether a read throws instead of returning bytes.</param>
    /// <param name="disposalFailure">Whether synchronous disposal throws.</param>
    private sealed class ObservedStream(int actualRead, bool readFailure = false, bool disposalFailure = false) : Stream
    {
        /// <summary>
        /// Number of times the wrapper calls the underlying read method.
        /// </summary>
        public int ReadCalls;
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
        /// Counts the read and returns the configured size unless the test injects an I/O failure.
        /// </summary>
        /// <param name="buffer">Caller buffer used only to determine the request size for asynchronous reads.</param>
        /// <param name="offset">Destination offset supplied by the caller and unused by the fixture.</param>
        /// <param name="count">Requested read size in bytes.</param>
        /// <returns>Smaller of the configured result size and the requested buffer length.</returns>
        /// <exception cref="IOException">When the test enables the read failure flag.</exception>
        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            if (readFailure) throw new IOException("Expected storage read failure.");
            return Math.Min(count, actualRead);
        }
        /// <summary>
        /// Counts the read and returns the configured size unless the test injects an I/O failure.
        /// </summary>
        /// <param name="buffer">Caller buffer used only to determine the request size for asynchronous reads.</param>
        /// <param name="cancellationToken">Cancellation token supplied by the caller and unused by this in-memory operation.</param>
        /// <returns>Smaller of the configured result size and the requested buffer length.</returns>
        /// <exception cref="IOException">When the test enables the read failure flag.</exception>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            if (readFailure) throw new IOException("Expected storage read failure.");
            return ValueTask.FromResult(Math.Min(buffer.Length, actualRead));
        }
        /// <summary>
        /// Disposes the underlying stream unless an I/O error is injected.
        /// </summary>
        /// <param name="disposing">Whether to release managed stream resources.</param>
        /// <exception cref="IOException">When the test enables the disposal failure flag.</exception>
        protected override void Dispose(bool disposing)
        {
            if (disposalFailure) throw new IOException("Expected stream disposal failure.");
            base.Dispose(disposing);
        }
        /// <summary>
        /// Completes the flush call without changing the read-only fixture.
        /// </summary>
        public override void Flush() { }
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
}
