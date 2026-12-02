using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using System.Buffers;
using System.Collections.ObjectModel;
using System.Text;

namespace scp.filestorage.Common;

/// <summary>Parses an already admitted, rate-limited HTTP body without MVC form buffering.</summary>
public sealed class StreamingMultipartReader(string temporaryRootPath)
{
    private const int MaxSections = 16;
    private const int MaxFieldBytes = 8 * 1024;
    private const int MaxMetadataBytes = 32 * 1024;
    private const int BufferSize = 64 * 1024;
    private static readonly UTF8Encoding MetadataEncoding = new(false, true);

    public static void ValidateContentType(string? contentType) => _ = GetBoundary(contentType);

    public async Task<StreamingMultipartFile> ReadAsync(
        HttpRequest request,
        long maxFileBytes,
        IReadOnlySet<string> allowedFieldNames,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(allowedFieldNames);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryRootPath);
        if (maxFileBytes <= 0 || maxFileBytes > long.MaxValue - 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(maxFileBytes));

        var boundary = GetBoundary(request.ContentType);
        var maxRequestBytes = maxFileBytes + 1024 * 1024;
        if (request.ContentLength > maxRequestBytes)
            throw TooLarge("The upload request exceeds its maximum size.");

        // Track actual request bytes, including framing, even for chunked requests. The tail
        // proves that a closing boundary, rather than an ignored epilogue, ended the request.
        var closingBoundary = Encoding.ASCII.GetBytes($"\r\n--{boundary}--");
        var body = new RequestBodyStream(request.Body, maxRequestBytes, closingBoundary);
        var reader = new MultipartReader(boundary, body)
        {
            HeadersCountLimit = 16,
            HeadersLengthLimit = 8192,
            BodyLengthLimit = Math.Max(maxFileBytes, MaxFieldBytes)
        };
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        string? temporaryPath = null;
        string? fileName = null;
        string? contentType = null;
        long fileSize = 0;
        var sectionCount = 0;
        var metadataBytes = 0;

        try
        {
            MultipartSection? section;
            while ((section = await ReadNextSectionAsync(reader, cancellationToken)) is not null)
            {
                if (++sectionCount > MaxSections)
                    throw TooLarge("Too many multipart sections.");
                if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition) ||
                    !disposition.DispositionType.Equals("form-data", StringComparison.OrdinalIgnoreCase) ||
                    !disposition.Name.HasValue)
                    throw Invalid("A valid form-data content disposition is required.");

                var name = HeaderUtilities.RemoveQuotes(disposition.Name).Value;
                if (string.IsNullOrWhiteSpace(name))
                    throw Invalid("A multipart section name is required.");

                if (disposition.FileName.HasValue || disposition.FileNameStar.HasValue)
                {
                    if (!name.Equals("file", StringComparison.OrdinalIgnoreCase) || temporaryPath is not null)
                        throw Invalid("Exactly one file section named 'file' is supported.");
                    try
                    {
                        var rawName = disposition.FileNameStar.HasValue ? disposition.FileNameStar : disposition.FileName;
                        fileName = FileStoragePathBuilder.NormalizeFileName(HeaderUtilities.RemoveQuotes(rawName).Value!);
                    }
                    catch (ArgumentException)
                    {
                        throw Invalid("The file name is invalid.");
                    }
                    if (!string.IsNullOrEmpty(section.ContentType) &&
                        !MediaTypeHeaderValue.TryParse(section.ContentType, out _))
                        throw Invalid("The file content type is invalid.");
                    contentType = section.ContentType;
                    EnsureTemporaryRoot();
                    temporaryPath = FileStoragePathBuilder.ResolveUnderRoot(temporaryRootPath, $"{Guid.CreateVersion7():N}.upload");
                    await using var output = CreateTemporaryFile(temporaryPath);
                    while (true)
                    {
                        var read = await ReadSectionAsync(section.Body, buffer.AsMemory(0, BufferSize), cancellationToken);
                        if (read == 0)
                            break;
                        if (read > maxFileBytes - fileSize)
                            throw TooLarge("The file exceeds its maximum size.");
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                        fileSize += read;
                    }
                    if (fileSize == 0)
                        throw Invalid("An empty file cannot be uploaded.");
                    await output.FlushAsync(cancellationToken);
                }
                else
                {
                    if (!allowedFieldNames.Any(allowed => allowed.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        throw Invalid($"Unsupported multipart field '{name}'.");
                    if (fields.ContainsKey(name))
                        throw Invalid($"Duplicate multipart field '{name}'.");
                    using var value = new MemoryStream();
                    while (true)
                    {
                        var read = await ReadSectionAsync(section.Body, buffer.AsMemory(0, MaxFieldBytes + 1), cancellationToken);
                        if (read == 0)
                            break;
                        if (read > MaxFieldBytes - value.Length || read > MaxMetadataBytes - metadataBytes)
                            throw TooLarge("Multipart metadata exceeds its maximum size.");
                        value.Write(buffer, 0, read);
                        metadataBytes += read;
                    }
                    try
                    {
                        fields.Add(name, MetadataEncoding.GetString(value.GetBuffer(), 0, (int)value.Length));
                    }
                    catch (DecoderFallbackException)
                    {
                        throw Invalid("Multipart metadata must contain valid UTF-8 text.");
                    }
                }
            }

            // MultipartReader can read ahead and ignores MIME epilogues. Complete bounded
            // HTTP consumption before returning so no registration precedes final validation.
            while (await body.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken) != 0) { }
            if (!body.HasValidEnding)
                throw Invalid("The multipart request has an invalid closing boundary or trailing content.");
            if (temporaryPath is null || fileName is null)
                throw Invalid("A file is required.");

            var result = new StreamingMultipartFile(temporaryPath, fileName, contentType, fileSize,
                new ReadOnlyDictionary<string, string>(fields));
            temporaryPath = null; // Ownership transfers only after every section and EOF validate.
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            if (temporaryPath is not null)
                DeleteTemporaryFile(temporaryPath);
        }
    }

    private static string GetBoundary(string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var mediaType) ||
            !mediaType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            throw Invalid("Content-Type must be multipart/form-data with a boundary.");
        var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
        if (string.IsNullOrEmpty(boundary) || boundary.Length > 128 || boundary[^1] == ' ' ||
            boundary.Any(c => !(char.IsAsciiLetterOrDigit(c) || "'()+_,-./:=? ".Contains(c))))
            throw Invalid("The multipart boundary is missing or invalid.");
        return boundary;
    }

    private static async Task<MultipartSection?> ReadNextSectionAsync(MultipartReader reader, CancellationToken cancellationToken)
    {
        try { return await reader.ReadNextSectionAsync(cancellationToken); }
        catch (InvalidDataException ex) { throw ParseError(ex); }
        catch (IOException ex) when (ex is not StreamingMultipartException and not BadHttpRequestException) { throw Invalid("The multipart request is incomplete.", ex); }
    }

    private static async ValueTask<int> ReadSectionAsync(Stream section, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try { return await section.ReadAsync(buffer, cancellationToken); }
        catch (InvalidDataException ex) { throw ParseError(ex); }
        catch (IOException ex) when (ex is not StreamingMultipartException and not BadHttpRequestException) { throw Invalid("The multipart request is incomplete.", ex); }
    }

    private static StreamingMultipartException ParseError(InvalidDataException error) =>
        error.Message.Contains("limit", StringComparison.OrdinalIgnoreCase)
            ? TooLarge("A multipart section or its headers exceed the configured limit.", error)
            : Invalid("The multipart request is malformed.", error);

    private void EnsureTemporaryRoot()
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(temporaryRootPath);
        else
            Directory.CreateDirectory(temporaryRootPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static FileStream CreateTemporaryFile(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = BufferSize,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    internal static void DeleteTemporaryFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static StreamingMultipartException Invalid(string message, Exception? inner = null) => new(message, 400, inner);
    private static StreamingMultipartException TooLarge(string message, Exception? inner = null) => new(message, 413, inner);

    private sealed class RequestBodyStream(Stream inner, long maximumBytes, byte[] closingBoundary) : Stream
    {
        private readonly byte[] _tail = new byte[closingBoundary.Length - 1];
        private int _tailCount;
        private long _readBytes;
        private bool _closingFound;
        private int _endBytes;
        public bool HasValidEnding => _closingFound && _endBytes is 0 or 2;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            if (read > maximumBytes - _readBytes)
                throw TooLarge("The upload request exceeds its maximum size.");
            _readBytes += read;
            Observe(buffer.Span[..read]);
            return read;
        }

        private void Observe(ReadOnlySpan<byte> bytes)
        {
            if (_closingFound)
            {
                ValidateEnding(bytes);
                return;
            }

            // Check a boundary split across source reads, then use the vectorized span
            // search for the rest. An epilogue cannot hide behind a second closing marker.
            Span<byte> joined = stackalloc byte[closingBoundary.Length * 2];
            _tail.AsSpan(0, _tailCount).CopyTo(joined);
            var prefixLength = Math.Min(bytes.Length, closingBoundary.Length - 1);
            bytes[..prefixLength].CopyTo(joined[_tailCount..]);
            var crossing = joined[..(_tailCount + prefixLength)].IndexOf(closingBoundary);
            var offset = crossing >= 0 ? crossing + closingBoundary.Length - _tailCount : -1;
            if (offset < 0)
            {
                var found = bytes.IndexOf(closingBoundary);
                if (found >= 0)
                    offset = found + closingBoundary.Length;
            }
            if (offset >= 0)
            {
                _closingFound = true;
                ValidateEnding(bytes[offset..]);
                return;
            }

            var suffixLength = Math.Min(bytes.Length, _tail.Length);
            var retained = Math.Min(_tailCount, _tail.Length - suffixLength);
            _tail.AsSpan(_tailCount - retained, retained).CopyTo(_tail);
            bytes[^suffixLength..].CopyTo(_tail.AsSpan(retained));
            _tailCount = retained + suffixLength;
        }

        private void ValidateEnding(ReadOnlySpan<byte> bytes)
        {
            foreach (var value in bytes)
            {
                if (_endBytes >= 2 || value != "\r\n"u8[_endBytes++])
                    throw Invalid("Trailing multipart content is not supported.");
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use asynchronous request-body reads.");
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public sealed class StreamingMultipartFile : IAsyncDisposable
{
    private int _disposed;
    public string TemporaryPath { get; }
    public string FileName { get; }
    public string? ContentType { get; }
    public long FileSize { get; }
    public IReadOnlyDictionary<string, string> Fields { get; }

    internal StreamingMultipartFile(string temporaryPath, string fileName, string? contentType, long fileSize,
        IReadOnlyDictionary<string, string> fields)
    {
        TemporaryPath = temporaryPath;
        FileName = fileName;
        ContentType = contentType;
        FileSize = fileSize;
        Fields = fields;
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            StreamingMultipartReader.DeleteTemporaryFile(TemporaryPath);
        return ValueTask.CompletedTask;
    }
}

public sealed class StreamingMultipartException(string message, int statusCode, Exception? inner = null) : IOException(message, inner)
{
    public int StatusCode { get; } = statusCode;
}
