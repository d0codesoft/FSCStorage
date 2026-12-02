// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace scp_fs_cli.Services
{
    /// <summary>Exposes a forward-only, length-bounded view of a stream for one multipart file slice.</summary>
    internal sealed class LimitedReadStream : Stream
    {
        /// <summary>Source stream positioned at the beginning of the selected file slice.</summary>
        private readonly Stream _inner;
        /// <summary>Maximum byte length exposed for the slice.</summary>
        private readonly long _length;
        /// <summary>Number of bytes consumed through the bounded view.</summary>
        private long _position;

        /// <summary>Initializes a new instance of the LimitedReadStream class.</summary>
        /// <param name="inner">Readable source positioned at the start of the slice. The wrapper owns its disposal.</param>
        /// <param name="length">Maximum slice length visible to the caller, measured in bytes.</param>
        public LimitedReadStream(Stream inner, long length)
        {
            _inner = inner;
            _length = length;
        }

        /// <summary>Gets whether the wrapped source supports reads.</summary>
        public override bool CanRead => _inner.CanRead;
        /// <summary>Gets false because the view only reads forward within its slice.</summary>
        public override bool CanSeek => false;
        /// <summary>Gets false because the view does not write to its source.</summary>
        public override bool CanWrite => false;
        /// <summary>Gets the maximum byte length visible through the slice.</summary>
        public override long Length => _length;

        /// <summary>Gets the number of bytes consumed through the slice. Setting it is unsupported.</summary>
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        /// <summary>Completes without flushing because the bounded view owns no write buffer.</summary>
        public override void Flush()
        {
        }

        /// <summary>Reads at most the remaining bytes in the slice and advances its reported position.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        /// <returns>Number of bytes read, or zero at the slice boundary or source EOF.</returns>
        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _length - _position;
            if (remaining <= 0)
                return 0;

            var bytesToRead = (int)Math.Min(count, remaining);
            var read = _inner.Read(buffer, offset, bytesToRead);
            _position += read;
            return read;
        }

        /// <summary>Reads within the slice boundary while honoring cancellation.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Number of bytes read, or zero at the slice boundary or source EOF.</returns>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var remaining = _length - _position;
            if (remaining <= 0)
                return 0;

            var bytesToRead = (int)Math.Min(buffer.Length, remaining);
            var read = await _inner.ReadAsync(buffer[..bytesToRead], cancellationToken).ConfigureAwait(false);
            _position += read;
            return read;
        }

        /// <summary>Rejects attempts to seek within the bounded forward-only view.</summary>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="origin">Reference point used to interpret the requested seek offset.</param>
        /// <returns>No position is returned because seeking is unsupported.</returns>
        /// <exception cref="NotSupportedException">The slice only supports forward reads.</exception>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>Rejects attempts to change the advertised slice size.</summary>
        /// <param name="value">Requested new length in bytes. Changing the length is unsupported.</param>
        /// <exception cref="NotSupportedException">The slice length is fixed at construction.</exception>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>Rejects writes to the read-only slice.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        /// <exception cref="NotSupportedException">The slice does not provide write access.</exception>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>Disposes the owned source during explicit disposal.</summary>
        /// <param name="disposing">True when invoked for explicit disposal of managed resources.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>Asynchronously disposes the source and completes base stream cleanup.</summary>
        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Wraps a stream and reports the number of bytes consumed by each read.</summary>
    internal sealed class ProgressReadStream : Stream
    {
        /// <summary>Source stream whose reads contribute progress measurements.</summary>
        private readonly Stream _inner;
        /// <summary>Callback invoked with the actual length of each read.</summary>
        private readonly Action<long> _onBytesRead;

        /// <summary>Initializes a new instance of the ProgressReadStream class.</summary>
        /// <param name="inner">Source stream to monitor. The wrapper owns its disposal.</param>
        /// <param name="onBytesRead">Callback receiving the number of payload bytes read from the local stream.</param>
        public ProgressReadStream(Stream inner, Action<long> onBytesRead)
        {
            _inner = inner;
            _onBytesRead = onBytesRead;
        }

        /// <summary>Gets whether the underlying stream supports reads.</summary>
        public override bool CanRead => _inner.CanRead;
        /// <summary>Gets whether the underlying stream supports seeking.</summary>
        public override bool CanSeek => _inner.CanSeek;
        /// <summary>Gets false because the wrapper rejects writes.</summary>
        public override bool CanWrite => false;
        /// <summary>Gets the length reported by the underlying stream.</summary>
        public override long Length => _inner.Length;

        /// <summary>Gets the position of the underlying stream in bytes.</summary>
        public override long Position
        {
            get => _inner.Position;
            set => _inner.Position = value;
        }

        /// <summary>Delegates flushing to the source stream.</summary>
        public override void Flush() => _inner.Flush();

        /// <summary>Reads from the inner stream and reports the number of bytes returned.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        /// <returns>Number of bytes returned by the inner stream.</returns>
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, count);
            if (read > 0)
                _onBytesRead(read);
            return read;
        }

        /// <summary>Reads asynchronously and reports actual bytes returned.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Number of bytes returned by the inner stream.</returns>
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            var read = await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
            if (read > 0)
                _onBytesRead(read);
            return read;
        }

        /// <summary>Reads asynchronously and reports actual bytes returned.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Number of bytes returned by the inner stream.</returns>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read > 0)
                _onBytesRead(read);
            return read;
        }

        /// <summary>Delegates a seek to the underlying stream without adding to the read progress count.</summary>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="origin">Reference point used to interpret the requested seek offset.</param>
        /// <returns>The new position reported by the underlying stream.</returns>
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        /// <summary>Delegates the requested length change to the underlying stream.</summary>
        /// <param name="value">Requested new length in bytes for the underlying stream.</param>
        public override void SetLength(long value) => _inner.SetLength(value);
        /// <summary>Rejects writes because the wrapper only observes reads.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        /// <exception cref="NotSupportedException">The wrapper only observes reads.</exception>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>Disposes the source stream when the wrapper is explicitly disposed.</summary>
        /// <param name="disposing">True when invoked for explicit disposal of managed resources.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }

        /// <summary>Asynchronously releases the source stream and completes base stream cleanup.</summary>
        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
