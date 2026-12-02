using SCP.StorageFSC.Services;

namespace SCP.StorageFSC.Tests;

public sealed class RateLimitedReadStreamTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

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

    private sealed class ObservedStream(int actualRead, bool readFailure = false, bool disposalFailure = false) : Stream
    {
        public int ReadCalls;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCalls++;
            if (readFailure) throw new IOException("Expected storage read failure.");
            return Math.Min(count, actualRead);
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            if (readFailure) throw new IOException("Expected storage read failure.");
            return ValueTask.FromResult(Math.Min(buffer.Length, actualRead));
        }
        protected override void Dispose(bool disposing)
        {
            if (disposalFailure) throw new IOException("Expected stream disposal failure.");
            base.Dispose(disposing);
        }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
