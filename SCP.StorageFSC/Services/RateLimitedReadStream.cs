namespace SCP.StorageFSC.Services;

/// <summary>Prepaid bounded reads of the final download representation; owns the response lifetime lease.</summary>
internal sealed class RateLimitedReadStream : Stream
{
    private readonly Stream _inner;
    private readonly FileTransferLimiter _limiter;
    private readonly IAsyncDisposable _slot;
    private int _disposed;

    public RateLimitedReadStream(Stream inner, FileTransferLimiter limiter, IAsyncDisposable slot)
    {
        _inner = inner;
        _limiter = limiter;
        _slot = slot;
    }

    public override bool CanRead => Volatile.Read(ref _disposed) == 0 && _inner.CanRead;
    public override bool CanSeek => Volatile.Read(ref _disposed) == 0 && _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override void Flush() => _inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var maximumBytes = MaximumReadLength(buffer.Length);
        if (maximumBytes == 0) return 0;
        try
        {
            using var reservation = _limiter.ReserveDownloadAsync(maximumBytes).AsTask().GetAwaiter().GetResult();
            var read = _inner.Read(buffer[..reservation.GrantedBytes]);
            reservation.Complete(read);
            return read;
        }
        catch (Exception exception) { MarkFailure(exception); throw; }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var maximumBytes = MaximumReadLength(buffer.Length);
        if (maximumBytes == 0) return 0;
        try
        {
            using var reservation = await _limiter.ReserveDownloadAsync(maximumBytes, cancellationToken);
            var read = await _inner.ReadAsync(buffer[..reservation.GrantedBytes], cancellationToken);
            reservation.Complete(read);
            return read;
        }
        catch (Exception exception) { MarkFailure(exception); throw; }
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try { _inner.Dispose(); }
            catch (Exception exception) { MarkFailure(exception); throw; }
            finally { _slot.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try { await _inner.DisposeAsync(); }
            catch (Exception exception) { MarkFailure(exception); throw; }
            finally { await _slot.DisposeAsync(); }
        }
        GC.SuppressFinalize(this);
    }

    private int MaximumReadLength(int requested)
    {
        var bounded = Math.Min(requested, 64 * 1024);
        return _inner.CanSeek ? (int)Math.Min(bounded, Math.Max(0, _inner.Length - _inner.Position)) : bounded;
    }
    private void MarkFailure(Exception exception)
    {
        if (_slot is TransferLease lease)
            lease.SetOutcome(exception is OperationCanceledException ? TransferOutcome.Cancelled : TransferOutcome.Failed);
    }
}
