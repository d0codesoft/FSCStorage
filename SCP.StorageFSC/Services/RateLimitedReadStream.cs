// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Services;

/// <summary>Prepaid bounded reads of the final download representation; owns the response lifetime lease.</summary>
internal sealed class RateLimitedReadStream : Stream
{
    /// <summary>Underlying download representation owned by the wrapper.</summary>
    private readonly Stream _inner;
    /// <summary>Limiter that grants read allowances from the shared download budget.</summary>
    private readonly FileTransferLimiter _limiter;
    /// <summary>Download admission lease held until the wrapper is disposed.</summary>
    private readonly IAsyncDisposable _slot;
    /// <summary>Interlocked state guarding against reads and repeated disposal.</summary>
    private int _disposed;

    /// <summary>Owns a download representation and the admission lease while reserving bandwidth for reads.</summary>
    /// <param name="inner">Download representation to read and dispose.</param>
    /// <param name="limiter">Shared limiter for reservation requests.</param>
    /// <param name="slot">Lease released when the wrapper is disposed.</param>
    public RateLimitedReadStream(Stream inner, FileTransferLimiter limiter, IAsyncDisposable slot)
    {
        _inner = inner;
        _limiter = limiter;
        _slot = slot;
    }

    /// <summary>Gets whether the wrapper is open and the representation supports reading.</summary>
    public override bool CanRead => Volatile.Read(ref _disposed) == 0 && _inner.CanRead;
    /// <summary>Gets whether the wrapper is open and the representation supports seeking.</summary>
    public override bool CanSeek => Volatile.Read(ref _disposed) == 0 && _inner.CanSeek;
    /// <summary>Gets false because the download wrapper only permits reads.</summary>
    public override bool CanWrite => false;
    /// <summary>Gets the underlying download representation length in bytes.</summary>
    public override long Length => _inner.Length;
    /// <summary>Gets or sets the byte position in the underlying representation.</summary>
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    /// <summary>Flushes the underlying representation.</summary>
    public override void Flush() => _inner.Flush();
    /// <summary>Performs one synchronous rate-limited read into an array segment.</summary>
    /// <param name="buffer">Destination array.</param>
    /// <param name="offset">Starting offset in the destination array.</param>
    /// <param name="count">Maximum number of requested bytes.</param>
    /// <returns>The number of bytes read, or zero when no bytes are available.</returns>
    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    /// <summary>Reserves download bandwidth and reads a bounded portion of the destination span.</summary>
    /// <param name="buffer">Destination for the representation bytes.</param>
    /// <returns>The number of bytes read, or zero when no bytes are available.</returns>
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

    /// <summary>Performs one asynchronous rate-limited read into an array segment.</summary>
    /// <param name="buffer">Destination array.</param>
    /// <param name="offset">Starting offset in the destination array.</param>
    /// <param name="count">Maximum number of requested bytes.</param>
    /// <param name="cancellationToken">Token used to cancel the reservation or read.</param>
    /// <returns>The number of bytes read, or zero when no bytes are available.</returns>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>Reserves bandwidth before reading one bounded portion of the representation.</summary>
    /// <param name="buffer">Destination memory for downloaded bytes.</param>
    /// <param name="cancellationToken">Token used to cancel the reservation or read.</param>
    /// <returns>The number of bytes consumed from the representation.</returns>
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

    /// <summary>Updates the underlying representation position without reading bytes.</summary>
    /// <param name="offset">Byte displacement relative to the origin.</param>
    /// <param name="origin">Reference point for the displacement.</param>
    /// <returns>New byte position in the representation.</returns>
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    /// <summary>Rejects attempts to change the length of the read-only representation.</summary>
    /// <param name="value">Requested new length in bytes.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Rejects attempts to write to the read-only representation.</summary>
    /// <param name="buffer">Source array provided by the caller.</param>
    /// <param name="offset">Starting offset in the source array.</param>
    /// <param name="count">Number of requested bytes to write.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Closes the underlying representation and releases the admission lease once.</summary>
    /// <param name="disposing">True when called for explicit disposal.</param>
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

    /// <summary>Asynchronously closes the representation and releases the admission lease once.</summary>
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

    /// <summary>Caps one read at 64 KiB and the remaining representation bytes when seekable.</summary>
    /// <param name="requested">Requested maximum number of bytes.</param>
    /// <returns>Maximum bytes to reserve before reading.</returns>
    private int MaximumReadLength(int requested)
    {
        var bounded = Math.Min(requested, 64 * 1024);
        return _inner.CanSeek ? (int)Math.Min(bounded, Math.Max(0, _inner.Length - _inner.Position)) : bounded;
    }
    /// <summary>Updates the lease outcome for a failed or cancelled representation operation.</summary>
    /// <param name="exception">Exception raised by the representation operation.</param>
    private void MarkFailure(Exception exception)
    {
        if (_slot is TransferLease lease)
            lease.SetOutcome(exception is OperationCanceledException ? TransferOutcome.Cancelled : TransferOutcome.Failed);
    }
}
