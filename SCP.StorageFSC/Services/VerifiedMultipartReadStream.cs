// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using System.Security.Cryptography;

namespace SCP.StorageFSC.Services;

/// <summary>Reads each immutable part once, checking its digest before advancing to the next.</summary>
/// <param name="parts">Part metadata in the sequence to assemble.</param>
/// <param name="uploadDirectory">Staging root beneath which every part must resolve.</param>
internal sealed class VerifiedMultipartReadStream(IReadOnlyList<MultipartUploadPart> parts, string uploadDirectory) : Stream
{
    /// <summary>
    /// Index in the supplied sequence of the active part, or the next part to open.
    /// </summary>
    private int _index;
    /// <summary>
    /// Open stream for the active staged part, or null between parts.
    /// </summary>
    private FileStream? _source;
    /// <summary>
    /// Incremental SHA-256 state for the active part, or null between parts.
    /// </summary>
    private IncrementalHash? _hash;
    /// <summary>
    /// Bytes consumed from the active part before its boundary digest check.
    /// </summary>
    private long _partBytes;
    /// <summary>
    /// Gets the cumulative bytes returned by the stream, saturated at the largest supported count.
    /// </summary>
    internal long BytesRead { get; private set; }
    /// <summary>
    /// Gets whether reading is supported. Use asynchronous reads.
    /// </summary>
    public override bool CanRead => true;
    /// <summary>
    /// Gets false because parts are read in sequence.
    /// </summary>
    public override bool CanSeek => false;
    /// <summary>
    /// Gets false because the stream only reads staged parts.
    /// </summary>
    public override bool CanWrite => false;
    /// <summary>
    /// Gets the stream length, which is unsupported for multipart assembly.
    /// </summary>
    /// <exception cref="NotSupportedException">The stream does not report a length.</exception>
    public override long Length => throw new NotSupportedException();
    /// <summary>
    /// Gets or sets the stream position, which is unsupported for multipart assembly.
    /// </summary>
    /// <exception cref="NotSupportedException">The stream does not support positioning.</exception>
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    /// <summary>
    /// Reads bytes from the current part and verifies its size and digest before opening the next part.
    /// </summary>
    /// <param name="buffer">Destination buffer for the bytes read.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The number of bytes read, or zero at the end of all parts or for an empty buffer.</returns>
    /// <exception cref="InvalidDataException">The staged part disagrees with the recorded length or checksum.</exception>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty) return 0;
        while (_index < parts.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var part = parts[_index];
            if (_source is null)
            {
                var path = FileStoragePathBuilder.ResolveUnderRoot(uploadDirectory, part.StorageKey, allowRooted: true);
                _source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (_source.Length != part.SizeInBytes) throw new InvalidDataException("A multipart part has an invalid size.");
                _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                _partBytes = 0;
            }
            var remaining = part.SizeInBytes - _partBytes;
            var maximum = remaining >= buffer.Length ? buffer.Length : (int)remaining + 1;
            var read = await _source.ReadAsync(buffer[..maximum], cancellationToken);
            if (read == 0)
            {
                var digest = Convert.ToHexString(_hash!.GetHashAndReset());
                if (_partBytes != part.SizeInBytes || !digest.Equals(part.ChecksumSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("A multipart part failed its integrity check.");
                await _source.DisposeAsync();
                _source = null;
                _hash.Dispose();
                _hash = null;
                _index++;
                continue;
            }
            if (read > remaining) throw new InvalidDataException("A multipart part exceeds its registered size.");
            _hash!.AppendData(buffer.Span[..read]);
            _partBytes += read;
            BytesRead = read > long.MaxValue - BytesRead ? long.MaxValue : BytesRead + read;
            return read;
        }
        return 0;
    }

    /// <summary>
    /// Reads verified multipart content into a range of the supplied array.
    /// </summary>
    /// <param name="buffer">Destination array for the part data.</param>
    /// <param name="offset">Zero-based position in the array at which to begin writing.</param>
    /// <param name="count">Maximum number of bytes to read.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The number of bytes read, or zero when no more bytes are available or the requested count is zero.</returns>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    /// <summary>
    /// Asynchronously closes the active part and disposes its hash state.
    /// </summary>
    public override async ValueTask DisposeAsync()
    {
        try { if (_source is not null) await _source.DisposeAsync(); }
        finally { _source = null; _hash?.Dispose(); _hash = null; }
        GC.SuppressFinalize(this);
    }
    /// <summary>
    /// Closes the active part and disposes its hash state when disposing managed resources.
    /// </summary>
    /// <param name="disposing">Whether to release managed resources.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing) { try { _source?.Dispose(); } finally { _source = null; _hash?.Dispose(); _hash = null; } }
        base.Dispose(disposing);
    }
    /// <summary>
    /// Rejects synchronous reads because multipart assembly uses asynchronous I/O.
    /// </summary>
    /// <param name="buffer">Destination array supplied by the caller.</param>
    /// <param name="offset">Destination offset supplied by the caller.</param>
    /// <param name="count">Requested byte count.</param>
    /// <returns>No result. The synchronous operation always throws.</returns>
    /// <exception cref="NotSupportedException">Synchronous reads are unsupported.</exception>
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use asynchronous multipart assembly.");
    /// <summary>
    /// Rejects flushing on the read-only assembly stream.
    /// </summary>
    /// <exception cref="NotSupportedException">The stream does not support flushing.</exception>
    public override void Flush() => throw new NotSupportedException();
    /// <summary>
    /// Rejects seeking because the stream advances sequentially through staged parts.
    /// </summary>
    /// <param name="offset">Requested offset relative to the supplied origin.</param>
    /// <param name="origin">Reference position for the requested offset.</param>
    /// <returns>No result. The operation always throws.</returns>
    /// <exception cref="NotSupportedException">The stream does not support seeking.</exception>
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    /// <summary>
    /// Rejects changes to the length of the read-only assembly stream.
    /// </summary>
    /// <param name="value">Requested new length in bytes.</param>
    /// <exception cref="NotSupportedException">The stream does not support changing its length.</exception>
    public override void SetLength(long value) => throw new NotSupportedException();
    /// <summary>
    /// Rejects attempts to write through the assembly stream.
    /// </summary>
    /// <param name="buffer">Source array supplied by the caller.</param>
    /// <param name="offset">Source offset supplied by the caller.</param>
    /// <param name="count">Requested byte count.</param>
    /// <exception cref="NotSupportedException">The stream does not support writing.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
