// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using System.Buffers;
using System.Collections.ObjectModel;
using System.Text;

namespace scp.filestorage.Common;

/// <summary>Parses an already admitted, rate-limited HTTP body without MVC form buffering.</summary>
/// <param name="temporaryRootPath">Directory used as the root of per-request staging files.</param>
public sealed class StreamingMultipartReader(string temporaryRootPath)
{
    /// <summary>Maximum number of MIME sections accepted in one request.</summary>
    private const int MaxSections = 16;
    /// <summary>Maximum permitted byte length of a single metadata value.</summary>
    private const int MaxFieldBytes = 8 * 1024;
    /// <summary>Maximum permitted combined byte length of metadata values.</summary>
    private const int MaxMetadataBytes = 32 * 1024;
    /// <summary>Buffer size used while reading the multipart input.</summary>
    private const int BufferSize = 64 * 1024;
    /// <summary>UTF-8 decoder used for form metadata, configured to reject malformed sequences.</summary>
    private static readonly UTF8Encoding MetadataEncoding = new(false, true);

    /// <summary>Validates the multipart content type and its boundary before a request body is read.</summary>
    /// <param name="contentType">Multipart Content-Type header supplied by the requester.</param>
    /// <exception cref="StreamingMultipartException">The request does not supply a supported multipart boundary.</exception>
    public static void ValidateContentType(string? contentType) => _ = GetBoundary(contentType);

    /// <summary>Streams one file into verified staging and validates all bounded metadata sections and the closing boundary.</summary>
    /// <param name="request">Payload specifying inputs for the selected service endpoint.</param>
    /// <param name="maxFileBytes">Largest accepted file payload, measured in bytes.</param>
    /// <param name="allowedFieldNames">Metadata field names that this upload endpoint accepts.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>Owned staged content and allowed metadata after complete multipart validation.</returns>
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
        StagedFile? artifact = null;
        string? fileName = null;
        string? contentType = null;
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
                    if (!name.Equals("file", StringComparison.OrdinalIgnoreCase) || artifact is not null)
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
                    try
                    {
                        artifact = await StagedFile.CreateAsync(new SectionReadStream(section.Body), temporaryRootPath,
                            maxFileBytes, null, cancellationToken);
                    }
                    catch (InvalidDataException ex) { throw TooLarge("The file exceeds its maximum size.", ex); }
                    if (artifact.Size == 0)
                        throw Invalid("An empty file cannot be uploaded.");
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
            if (artifact is null || fileName is null)
                throw Invalid("A file is required.");

            var result = new StreamingMultipartFile(artifact, fileName, contentType,
                new ReadOnlyDictionary<string, string>(fields));
            artifact = null; // Ownership transfers only after every section and EOF validate.
            return result;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            if (artifact is not null)
                await artifact.DisposeAsync();
        }
    }

    /// <summary>Extracts and validates the boundary from the supplied multipart media type.</summary>
    /// <param name="contentType">Multipart Content-Type header supplied by the requester.</param>
    /// <returns>The validated multipart boundary without enclosing quotes.</returns>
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

    /// <summary>Advances the multipart parser and maps section-header failures into request errors.</summary>
    /// <param name="reader">JSON reader positioned at the status value.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The next section, or null when the reader reaches the closing delimiter.</returns>
    private static async Task<MultipartSection?> ReadNextSectionAsync(MultipartReader reader, CancellationToken cancellationToken)
    {
        try { return await reader.ReadNextSectionAsync(cancellationToken); }
        catch (InvalidDataException ex) { throw ParseError(ex); }
        catch (IOException ex) when (ex is not StreamingMultipartException and not BadHttpRequestException) { throw Invalid("The multipart request is incomplete.", ex); }
    }

    /// <summary>Reads a section through the parser and translates malformed content into an upload error.</summary>
    /// <param name="section">Currently active multipart section to read.</param>
    /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>Number of bytes read, or zero at the end of the section.</returns>
    private static async ValueTask<int> ReadSectionAsync(Stream section, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        try { return await section.ReadAsync(buffer, cancellationToken); }
        catch (InvalidDataException ex) { throw ParseError(ex); }
        catch (IOException ex) when (ex is not StreamingMultipartException and not BadHttpRequestException) { throw Invalid("The multipart request is incomplete.", ex); }
    }

    /// <summary>Normalizes a multipart parsing error into the appropriate request status.</summary>
    /// <param name="error">Parser failure to normalize to an upload rejection.</param>
    /// <returns>Upload exception representing the appropriate parse rejection.</returns>
    private static StreamingMultipartException ParseError(InvalidDataException error) =>
        error.Message.Contains("limit", StringComparison.OrdinalIgnoreCase)
            ? TooLarge("A multipart section or its headers exceed the configured limit.", error)
            : Invalid("The multipart request is malformed.", error);

    /// <summary>Constructs an error for malformed multipart syntax or content.</summary>
    /// <param name="message">Operation context included in an error message.</param>
    /// <param name="inner">Underlying parser or stream failure to preserve as diagnostic context.</param>
    /// <returns>An upload exception that maps to an invalid request response.</returns>
    private static StreamingMultipartException Invalid(string message, Exception? inner = null) => new(message, 400, inner);
    /// <summary>Constructs an error for a multipart request exceeding a size limit.</summary>
    /// <param name="message">Operation context included in an error message.</param>
    /// <param name="inner">Underlying parser or stream failure to preserve as diagnostic context.</param>
    /// <returns>An upload exception that maps to a payload-too-large response.</returns>
    private static StreamingMultipartException TooLarge(string message, Exception? inner = null) => new(message, 413, inner);

    /// <summary>Exposes the active multipart section as a stream for the staging writer.</summary>
    /// <param name="section">Currently active multipart section to read.</param>
    private sealed class SectionReadStream(Stream section) : Stream
    {
        /// <summary>Reads the multipart section through the parser's error translation path.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Bytes read from the section, or zero when the section ends.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ReadSectionAsync(section, buffer, cancellationToken);
        /// <summary>Gets whether the token grants permission to read files.</summary>
        public override bool CanRead => true;
        /// <summary>Gets false because the multipart section is forward-only.</summary>
        public override bool CanSeek => false;
        /// <summary>Gets whether the token grants permission to upload files.</summary>
        public override bool CanWrite => false;
        /// <summary>Gets the unsupported length property for the streaming section.</summary>
        public override long Length => throw new NotSupportedException();
        /// <summary>Gets the unsupported cursor position for the forward-only section.</summary>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        /// <summary>Rejects synchronous reads because this view supports asynchronous section reads.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        /// <returns>No byte count is returned because synchronous reads are unsupported.</returns>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        /// <summary>Completes without writing because the section view produces only reads.</summary>
        public override void Flush() => throw new NotSupportedException();
        /// <summary>Rejects attempts to reposition the multipart section.</summary>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="origin">Reference point used to interpret the requested seek offset.</param>
        /// <returns>No position is returned because seeking is unsupported.</returns>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>Rejects attempts to change the length of the request section.</summary>
        /// <param name="value">Requested new section length in bytes. The section is not resizable.</param>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>Rejects writes to the multipart request section.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>Observes bytes from the request body to verify the multipart closing boundary.</summary>
    /// <param name="inner">Underlying parser or stream failure to preserve as diagnostic context.</param>
    /// <param name="maximumBytes">Maximum number of request body bytes the observer permits.</param>
    /// <param name="closingBoundary">Expected byte sequence that terminates the multipart body.</param>
    private sealed class RequestBodyStream(Stream inner, long maximumBytes, byte[] closingBoundary) : Stream
    {
        /// <summary>Small trailing window used to find a delimiter that crosses read boundaries.</summary>
        private readonly byte[] _tail = new byte[closingBoundary.Length - 1];
        /// <summary>Number of bytes already available in the trailing window.</summary>
        private int _tailCount;
        /// <summary>Total request bytes observed and checked against the body limit.</summary>
        private long _readBytes;
        /// <summary>Whether the observer previously recognized the closing delimiter.</summary>
        private bool _closingFound;
        /// <summary>Count of accepted bytes observed after the closing delimiter.</summary>
        private int _endBytes;
        /// <summary>Gets whether the observer found a valid closing delimiter and accepted trailing bytes.</summary>
        public bool HasValidEnding => _closingFound && _endBytes is 0 or 2;

        /// <summary>Reads through the bounded observation path so the closing delimiter can be checked across buffers.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Bytes read from the observed body, or zero when it reaches EOF.</returns>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await inner.ReadAsync(buffer, cancellationToken);
            if (read > maximumBytes - _readBytes)
                throw TooLarge("The upload request exceeds its maximum size.");
            _readBytes += read;
            Observe(buffer.Span[..read]);
            return read;
        }

        /// <summary>Tracks the recent bytes needed to recognize the multipart delimiter across reads.</summary>
        /// <param name="bytes">File bytes to upload or byte count to format, according to the operation.</param>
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

        /// <summary>Checks that bytes following the closing delimiter form an allowed ending.</summary>
        /// <param name="bytes">File bytes to upload or byte count to format, according to the operation.</param>
        private void ValidateEnding(ReadOnlySpan<byte> bytes)
        {
            foreach (var value in bytes)
            {
                if (_endBytes >= 2 || value != "\r\n"u8[_endBytes++])
                    throw Invalid("Trailing multipart content is not supported.");
            }
        }

        /// <summary>Reads through the bounded observation path so the closing delimiter can be checked across buffers.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        /// <param name="cancellationToken">Token used to cancel the operation.</param>
        /// <returns>Bytes read from the observed body, or zero when it reaches EOF.</returns>
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        /// <summary>Gets whether the token grants permission to read files.</summary>
        public override bool CanRead => true;
        /// <summary>Gets false because the multipart body is observed in forward order.</summary>
        public override bool CanSeek => false;
        /// <summary>Gets whether the token grants permission to upload files.</summary>
        public override bool CanWrite => false;
        /// <summary>Gets the unsupported length property for the streamed request body.</summary>
        public override long Length => throw new NotSupportedException();
        /// <summary>Gets the unsupported cursor property for the forward-only request observer.</summary>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        /// <summary>Rejects synchronous reads so all request bytes pass through the asynchronous observer.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        /// <returns>No byte count is returned because synchronous reads are unsupported.</returns>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use asynchronous request-body reads.");
        /// <summary>Completes without emitting data because this read observer has no output buffer.</summary>
        public override void Flush() => throw new NotSupportedException();
        /// <summary>Rejects attempts to reposition the underlying request body.</summary>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="origin">Reference point used to interpret the requested seek offset.</param>
        /// <returns>No position is returned because seeking is unsupported.</returns>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>Rejects attempts to set an artificial body length.</summary>
        /// <param name="value">Requested new body length in bytes. The observer cannot change it.</param>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>Rejects attempts to write into the observed upload body.</summary>
        /// <param name="buffer">Destination buffer for a read, or source buffer for the unsupported write overload.</param>
        /// <param name="offset">Byte offset within the buffer, or seek offset against the selected origin.</param>
        /// <param name="count">Maximum number of bytes requested from the supplied buffer range.</param>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>Owns staged upload content and exposes the validated form metadata.</summary>
public sealed class StreamingMultipartFile : IAsyncDisposable
{
    /// <summary>Gets the verified artifact that owns the staged data and recorded checksum information.</summary>
    internal StagedFile Artifact { get; }
    /// <summary>Gets the path to the current artifact's temporary content file.</summary>
    public string TemporaryPath => Artifact.TemporaryPath;
    /// <summary>Gets the original file name displayed to the user.</summary>
    public string FileName { get; }
    /// <summary>Gets the media type associated with the file content.</summary>
    public string? ContentType { get; }
    /// <summary>Gets the length of the validated file content in bytes.</summary>
    public long FileSize => Artifact.Size;
    /// <summary>Gets the validated metadata values keyed by the multipart field names.</summary>
    public IReadOnlyDictionary<string, string> Fields { get; }

    /// <summary>Initializes a new instance of the StreamingMultipartFile class.</summary>
    /// <param name="artifact">Verified staged file whose lifetime this upload result owns.</param>
    /// <param name="fileName">Original file name submitted with the file content.</param>
    /// <param name="contentType">Multipart Content-Type header supplied by the requester.</param>
    /// <param name="fields">Validated form values associated with the uploaded file.</param>
    internal StreamingMultipartFile(StagedFile artifact, string fileName, string? contentType,
        IReadOnlyDictionary<string, string> fields)
    {
        Artifact = artifact;
        FileName = fileName;
        ContentType = contentType;
        Fields = fields;
    }

    /// <summary>Disposes the staged artifact and releases its temporary file.</summary>
    public ValueTask DisposeAsync() => Artifact.DisposeAsync();
}

/// <summary>Carries a parsing or size rejection together with the HTTP status used by the upload endpoint.</summary>
/// <param name="message">Operation context included in an error message.</param>
/// <param name="statusCode">HTTP response status used to classify the failure.</param>
/// <param name="inner">Underlying parser or stream failure to preserve as diagnostic context.</param>
public sealed class StreamingMultipartException(string message, int statusCode, Exception? inner = null) : IOException(message, inner)
{
    /// <summary>Gets the HTTP response status selected for this parsing failure.</summary>
    public int StatusCode { get; } = statusCode;
}
