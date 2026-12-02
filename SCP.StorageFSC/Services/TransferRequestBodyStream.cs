namespace SCP.StorageFSC.Services;

/// <summary>Accounts HTTP request-body bytes, including MIME framing, before reading them.</summary>
internal sealed class TransferRequestBodyStream(Stream inner, FileTransferLimiter limiter, long? contentLength = null) : Stream
{
    // Kestrel commonly returns a partial read. A modest network quantum bounds conservative
    // unused charging without coupling the pooled disk buffer to bandwidth scheduling.
    private const int ReadQuantum = 16 * 1024;
    private long? _remaining = contentLength;
    private bool _eof;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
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
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
