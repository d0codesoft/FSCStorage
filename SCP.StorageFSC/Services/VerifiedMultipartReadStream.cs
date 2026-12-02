using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using System.Security.Cryptography;

namespace SCP.StorageFSC.Services;

/// <summary>Reads each immutable part once, checking its digest before advancing to the next.</summary>
internal sealed class VerifiedMultipartReadStream(IReadOnlyList<MultipartUploadPart> parts, string uploadDirectory) : Stream
{
    private int _index;
    private FileStream? _source;
    private IncrementalHash? _hash;
    private long _partBytes;
    internal long BytesRead { get; private set; }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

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

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override async ValueTask DisposeAsync()
    {
        try { if (_source is not null) await _source.DisposeAsync(); }
        finally { _source = null; _hash?.Dispose(); _hash = null; }
        GC.SuppressFinalize(this);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { try { _source?.Dispose(); } finally { _source = null; _hash?.Dispose(); _hash = null; } }
        base.Dispose(disposing);
    }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use asynchronous multipart assembly.");
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
