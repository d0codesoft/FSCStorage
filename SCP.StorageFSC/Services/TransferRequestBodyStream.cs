// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Services;

/// <summary>Accounts HTTP request-body bytes, including MIME framing, before reading them.</summary>
/// <param name="inner">Server-owned request body to read.</param>
/// <param name="limiter">Limiter supplying prepaid upload reservations.</param>
/// <param name="contentLength">Advertised request size in bytes, or null if no size was supplied.</param>
internal sealed class TransferRequestBodyStream(Stream inner, FileTransferLimiter limiter, long? contentLength = null) : Stream
{
    // Kestrel commonly returns a partial read. A modest network quantum bounds conservative
    // unused charging without coupling the pooled disk buffer to bandwidth scheduling.
    /// <summary>Maximum bytes requested from the upload budget for one HTTP body read.</summary>
    private const int ReadQuantum = 16 * 1024;
    /// <summary>Advertised request bytes left to read, or null when the length is unknown.</summary>
    private long? _remaining = contentLength;
    /// <summary>Whether the underlying stream returned end of input or the advertised length was read.</summary>
    private bool _eof;
    /// <summary>Gets true because the accounting wrapper exposes request body reads.</summary>
    public override bool CanRead => true;
    /// <summary>Gets false because the request body wrapper does not support seeking.</summary>
    public override bool CanSeek => false;
    /// <summary>Gets false because the request body wrapper does not support writes.</summary>
    public override bool CanWrite => false;
    /// <summary>Gets the length, which the streaming wrapper does not expose.</summary>
    public override long Length => throw new NotSupportedException();
    /// <summary>Gets or sets the position, an operation this streaming wrapper does not support.</summary>
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    /// <summary>Synchronously reads an array segment through the upload budget.</summary>
    /// <param name="buffer">Destination array.</param>
    /// <param name="offset">Starting offset in the destination array.</param>
    /// <param name="count">Maximum requested bytes.</param>
    /// <returns>Number of request bytes read, or zero at end of input.</returns>
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    /// <summary>Asynchronously reads an array segment through the upload budget.</summary>
    /// <param name="buffer">Destination array.</param>
    /// <param name="offset">Starting offset in the destination array.</param>
    /// <param name="count">Maximum requested bytes.</param>
    /// <param name="cancellationToken">Token used to cancel the reservation and read.</param>
    /// <returns>Number of request bytes read, or zero at end of input.</returns>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    /// <summary>Reserves upload budget, reads a bounded segment, and accounts for actual bytes. Rejects premature EOF for a declared body length.</summary>
    /// <param name="buffer">Destination memory for request body bytes.</param>
    /// <param name="cancellationToken">Token used to cancel the reservation and read.</param>
    /// <returns>Number of request bytes read, or zero when the buffer is empty or input is complete.</returns>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty || _eof || _remaining == 0) return 0;
        var maximum = (int)Math.Min(Math.Min(buffer.Length, ReadQuantum), _remaining ?? long.MaxValue);
        using var grant = await limiter.ReserveUploadAsync(maximum, cancellationToken);
        var read = await inner.ReadAsync(buffer[..grant.GrantedBytes], cancellationToken);
        grant.Complete(read);
        if (read == 0 && _remaining > 0)
            throw new BadHttpRequestException("The request body is shorter than its Content-Length.");
        if (_remaining.HasValue) _remaining -= read;
        _eof = read == 0 || _remaining == 0;
        return read;
    }
    // The server owns the HTTP body; disposing this accounting view must not close it.
    /// <summary>Leaves the underlying server-owned request stream untouched.</summary>
    public override void Flush() { }
    /// <summary>Rejects seeking in the streamed request body.</summary>
    /// <param name="offset">Requested byte displacement.</param>
    /// <param name="origin">Reference point for the displacement.</param>
    /// <returns>No value because seeking is unsupported.</returns>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <summary>Rejects attempts to change the streamed request body length.</summary>
    /// <param name="value">Requested new length in bytes.</param>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>Rejects attempts to write to the incoming request body.</summary>
    /// <param name="buffer">Source array provided by the caller.</param>
    /// <param name="offset">Starting offset in the source array.</param>
    /// <param name="count">Requested number of bytes to write.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
