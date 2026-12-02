// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using SCP.StorageFSC.SecurityPermission;
using scp.filestorage.Common;
using System.Text;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises streaming MIME parsing, metadata order, size and syntax limits, and cleanup of staged files.
/// </summary>
public sealed class StreamingMultipartReaderTests : IDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-multipart-parser", Guid.NewGuid().ToString("N"));
    /// <summary>
    /// Case-insensitive set of metadata fields the parser accepts for these fixture requests.
    /// </summary>
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "category", "externalKey" };

    /// <summary>
    /// Verifies that metadata is parsed correctly even when the file section is encountered first.
    /// </summary>
    /// <param name="metadataFirst">Whether metadata precedes the file section in the body.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadAsync_ChunkedBodyPreservesMetadataOnEitherSideOfFile(bool metadataFirst)
    {
        var field = Field("category", "documents");
        var request = Request(metadataFirst ? field + FileSection("hello") : FileSection("hello") + field);
        Assert.Null(request.ContentLength);
        var result = await new StreamingMultipartReader(_root).ReadAsync(request, 1024, AllowedFields, TestContext.Current.CancellationToken);
        var path = result.TemporaryPath;
        try
        {
            Assert.Equal("document.txt", result.FileName);
            Assert.Equal("text/plain", result.ContentType);
            Assert.Equal(5, result.FileSize);
            Assert.Equal("documents", result.Fields["category"]);
            Assert.Equal("2CF24DBA5FB0A30E26E83B2AC5B9E29E1B161E5C1FA7425E73043362938B9824", result.Artifact.Sha256);
            Assert.Equal("86A61036", result.Artifact.Crc32);
            Assert.Equal("hello"u8.ToArray(), result.Artifact.Sample.ToArray());
            Assert.Equal(5, result.Artifact.Size);
            Assert.Equal("hello", await System.IO.File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        }
        finally
        {
            await result.DisposeAsync();
        }
        Assert.False(System.IO.File.Exists(path));
    }

    /// <summary>
    /// Verifies that invalid trailing content causes parsing to fail and deletes the staged file.
    /// </summary>
    /// <param name="invalidKind">Type of invalid content appended after the file.</param>
    [Theory]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("second-file")]
    [InlineData("truncated")]
    [InlineData("epilogue")]
    [InlineData("epilogue-with-boundary")]
    public async Task ReadAsync_InvalidContentAfterFileRejectsAndDeletesStagedFile(string invalidKind)
    {
        var sections = FileSection("hello");
        sections += invalidKind switch
        {
            "duplicate" => Field("category", "one") + Field("CATEGORY", "two"),
            "unknown" => Field("unexpected", "value"),
            "second-file" => FileSection("again"),
            _ => ""
        };
        var epilogue = invalidKind switch
        {
            "epilogue" => "unvalidated trailer",
            "epilogue-with-boundary" => "unvalidated trailer\r\n--test-boundary--\r\n",
            _ => ""
        };
        var request = Request(sections, finalBoundary: invalidKind != "truncated", epilogue: epilogue);
        var error = await Assert.ThrowsAsync<StreamingMultipartException>(() => new StreamingMultipartReader(_root).ReadAsync(
            request, 1024, AllowedFields, TestContext.Current.CancellationToken));
        Assert.Equal(400, error.StatusCode);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that limits apply to bytes actually read and that an over-limit upload leaves no temporary file.
    /// </summary>
    /// <param name="limitKind">Limit to exceed during the test.</param>
    [Theory]
    [InlineData("file")]
    [InlineData("field")]
    [InlineData("headers")]
    [InlineData("sections")]
    [InlineData("total-metadata")]
    [InlineData("header-length")]
    public async Task ReadAsync_ActualContentLimitsRejectAndDeleteTemporaryFiles(string limitKind)
    {
        var sections = limitKind switch
        {
            "file" => FileSection(new string('x', 1025)),
            "field" => FileSection("hello") + Field("category", new string('x', 8193)),
            "headers" => "--test-boundary\r\nContent-Disposition: form-data; name=\"file\"; filename=\"document.txt\"\r\n" +
                         string.Concat(Enumerable.Range(0, 17).Select(i => $"X-Test-{i}: value\r\n")) + "\r\nhello\r\n",
            "header-length" => "--test-boundary\r\nContent-Disposition: form-data; name=\"file\"; filename=\"document.txt\"\r\nX-Test: " + new string('x', 8192) + "\r\n\r\nhello\r\n",
            "total-metadata" => FileSection("hello") + string.Concat(Enumerable.Range(0, 5).Select(i => Field($"field{i}", new string('x', 8192)))),
            _ => string.Concat(Enumerable.Range(0, 17).Select(i => Field($"field{i}", "value"))) + FileSection("hello")
        };
        var allowed = limitKind is "sections" or "total-metadata" ? Enumerable.Range(0, 17).Select(i => $"field{i}").ToHashSet() : AllowedFields;
        var error = await Assert.ThrowsAsync<StreamingMultipartException>(() => new StreamingMultipartReader(_root).ReadAsync(
            Request(sections), 1024, allowed, TestContext.Current.CancellationToken));
        Assert.Equal(413, error.StatusCode);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that the reader rejects a file section with missing or unsafe identifying content.
    /// </summary>
    /// <param name="value">Test value used to construct the rejected file section.</param>
    [Theory]
    [InlineData("")]
    [InlineData("../..")]
    [InlineData("bad:name.txt")]
    public async Task ReadAsync_EmptyOrUnsafeFileRejects(string value)
    {
        var sections = value == "" ? FileSection("") : FileSection("hello", value);
        await Assert.ThrowsAsync<StreamingMultipartException>(() => new StreamingMultipartReader(_root).ReadAsync(
            Request(sections), 1024, AllowedFields, TestContext.Current.CancellationToken));
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that a malformed or incompatible media type is rejected before reading the request body.
    /// </summary>
    /// <param name="contentType">Content-Type header supplied to the parser.</param>
    [Theory]
    [InlineData("multipart/form-data")]
    [InlineData("application/octet-stream")]
    [InlineData("multipart/form-data; boundary=\"\"")]
    public async Task ReadAsync_InvalidContentTypeRejectsBeforeConsumption(string contentType)
    {
        var request = Request(FileSection("hello"));
        request.ContentType = contentType;
        await Assert.ThrowsAsync<StreamingMultipartException>(() => new StreamingMultipartReader(_root).ReadAsync(
            request, 1024, AllowedFields, TestContext.Current.CancellationToken));
        Assert.Equal(0, request.Body.Position);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that cancellation during a file section removes its partial staged content.
    /// </summary>
    [Fact]
    public async Task ReadAsync_CancellationDuringFileCleansStaging()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var request = Request(FileSection(new string('x', 20000)));
        request.Body = new CancellingStream(request.Body, cancellation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new StreamingMultipartReader(_root).ReadAsync(
            request, 30000, AllowedFields, cancellation.Token));
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that a closing delimiter is recognized when split across successive one-byte reads.
    /// </summary>
    [Fact]
    public async Task ReadAsync_ClosingBoundarySplitAcrossSingleByteReadsValidates()
    {
        var request = Request(FileSection("hello"));
        request.Body = new FragmentedStream(request.Body);
        await using var result = await new StreamingMultipartReader(_root).ReadAsync(
            request, 1024, AllowedFields, TestContext.Current.CancellationToken);
        Assert.Equal(5, result.FileSize);
    }

    /// <summary>
    /// Verifies that a boundary-like substring outside a delimiter line is preserved as file data.
    /// </summary>
    /// <param name="content">File content containing a boundary-like substring.</param>
    [Theory]
    [InlineData("binary--test-boundary--substring")]
    [InlineData("binary\n--test-boundary--substring")]
    public async Task ReadAsync_BoundarySubstringOutsideMimeDelimiterLineRemainsFileContent(string content)
    {
        await using var result = await new StreamingMultipartReader(_root).ReadAsync(
            Request(FileSection(content)), 1024, AllowedFields, TestContext.Current.CancellationToken);
        Assert.Equal(content, await System.IO.File.ReadAllTextAsync(result.TemporaryPath, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that the reader rejects an oversized boundary before consuming the request body.
    /// </summary>
    [Fact]
    public async Task ReadAsync_OversizedBoundaryRejectsBeforeConsumption()
    {
        var request = Request(FileSection("hello"));
        request.ContentType = "multipart/form-data; boundary=" + new string('x', 129);
        await Assert.ThrowsAsync<StreamingMultipartException>(() => new StreamingMultipartReader(_root).ReadAsync(
            request, 1024, AllowedFields, TestContext.Current.CancellationToken));
        Assert.Equal(0, request.Body.Position);
    }

    /// <summary>
    /// Verifies that a request-body exception keeps the server's original HTTP status when propagated through parsing.
    /// </summary>
    /// <param name="statusCode">Status carried by the simulated server exception.</param>
    /// <param name="duringFile">Whether the exception occurs during the file section.</param>
    [Theory]
    [InlineData(400, false)]
    [InlineData(413, false)]
    [InlineData(400, true)]
    [InlineData(413, true)]
    public async Task ReadAsync_ServerRequestFailurePreservesOriginalHttpStatus(int statusCode, bool duringFile)
    {
        var request = Request(FileSection(new string('x', 2000)));
        var expected = new BadHttpRequestException("The HTTP server rejected the body.", statusCode);
        request.Body = new RejectedBody(request.Body, expected, duringFile);

        var actual = await Assert.ThrowsAsync<BadHttpRequestException>(() => new StreamingMultipartReader(_root).ReadAsync(
            request, 4096, AllowedFields, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(statusCode, actual.StatusCode);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that disabling form binding removes body-based providers while keeping query parameters available.
    /// </summary>
    [Fact]
    public void DisableFormValueModelBinding_PreservesQueryProvidersWithoutBodyProviders()
    {
        var factories = new List<IValueProviderFactory>
        {
            new FormValueProviderFactory(), new JQueryFormValueProviderFactory(),
            new FormFileValueProviderFactory(), new QueryStringValueProviderFactory()
        };
        var context = new ResourceExecutingContext(new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()),
            new List<IFilterMetadata>(), factories);
        new DisableFormValueModelBindingAttribute().OnResourceExecuting(context);
        Assert.IsType<QueryStringValueProviderFactory>(Assert.Single(context.ValueProviderFactories));
    }

    /// <summary>
    /// Builds a metadata section using the test request's multipart delimiter.
    /// </summary>
    /// <param name="name">Name of the form-data field.</param>
    /// <param name="value">Text supplied as the field value.</param>
    /// <returns>Encoded form section as text, including its leading delimiter.</returns>
    private static string Field(string name, string value) => $"--test-boundary\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n";
    /// <summary>
    /// Builds a plain-text file section for the multipart reader.
    /// </summary>
    /// <param name="value">Text carried as file content.</param>
    /// <param name="fileName">File name supplied in the disposition header.</param>
    /// <returns>Encoded file section using the fixture boundary.</returns>
    private static string FileSection(string value, string fileName = "document.txt") =>
        $"--test-boundary\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{fileName}\"\r\nContent-Type: text/plain\r\n\r\n{value}\r\n";

    /// <summary>
    /// Builds a multipart HTTP request with controlled closing syntax.
    /// </summary>
    /// <param name="sections">Encoded multipart sections sent in the body.</param>
    /// <param name="finalBoundary">Whether to append the closing delimiter.</param>
    /// <param name="epilogue">Optional text to append after the sections and closing delimiter, when present.</param>
    /// <returns>HTTP request backed by an in-memory body.</returns>
    private static HttpRequest Request(string sections, bool finalBoundary = true, string epilogue = "")
    {
        var request = new DefaultHttpContext().Request;
        request.ContentType = "multipart/form-data; boundary=test-boundary";
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(sections + (finalBoundary ? "--test-boundary--\r\n" : "") + epilogue));
        return request;
    }

    /// <summary>
    /// Asserts that the fixture's temporary directory contains no staged files.
    /// </summary>
    private void AssertNoArtifacts()
    {
        if (Directory.Exists(_root))
            Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    /// <summary>
    /// Removes the temporary directory and any content created by the test.
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    /// <summary>
    /// Cancels the request during body reads while delegating stream data to its source.
    /// </summary>
    /// <param name="inner">Source of the multipart body.</param>
    /// <param name="cancellation">Cancellation source triggered during a read.</param>
    private sealed class CancellingStream(Stream inner, CancellationTokenSource cancellation) : Stream
    {
        /// <summary>
        /// Number of reads used to trigger cancellation on the third attempt.
        /// </summary>
        private int _reads;
        /// <summary>
        /// Gets a value indicating that the fixture accepts read operations.
        /// </summary>
        public override bool CanRead => true;
        /// <summary>
        /// Gets a value indicating that the fixture does not support seeking.
        /// </summary>
        public override bool CanSeek => false;
        /// <summary>
        /// Gets a value indicating that the fixture does not support writing.
        /// </summary>
        public override bool CanWrite => false;
        /// <summary>
        /// Gets the unsupported length of the fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream length is requested.</exception>
        public override long Length => throw new NotSupportedException();
        /// <summary>
        /// Gets or sets the unsupported position of the nonseekable fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream position is read or changed.</exception>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        /// <summary>
        /// Cancels the fixture on the third read and otherwise delegates reads of at most 1024 bytes.
        /// </summary>
        /// <param name="buffer">Destination buffer for the bytes read.</param>
        /// <param name="cancellationToken">Token checked before or during the read.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_reads == 3)
                cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return await inner.ReadAsync(buffer[..Math.Min(buffer.Length, 1024)], cancellationToken);
        }
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Flush() => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="origin">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="value">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Limits asynchronous body reads to one byte to exercise delimiter parsing across read boundaries.
    /// </summary>
    /// <param name="inner">Underlying multipart body stream.</param>
    private sealed class FragmentedStream(Stream inner) : Stream
    {
        /// <summary>
        /// Gets a value indicating that the fixture accepts read operations.
        /// </summary>
        public override bool CanRead => true;
        /// <summary>
        /// Gets a value indicating that the fixture does not support seeking.
        /// </summary>
        public override bool CanSeek => false;
        /// <summary>
        /// Gets a value indicating that the fixture does not support writing.
        /// </summary>
        public override bool CanWrite => false;
        /// <summary>
        /// Gets the unsupported length of the fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream length is requested.</exception>
        public override long Length => throw new NotSupportedException();
        /// <summary>
        /// Gets or sets the unsupported position of the nonseekable fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream position is read or changed.</exception>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        /// <summary>
        /// Limits each delegated read to one byte to exercise split delimiters.
        /// </summary>
        /// <param name="buffer">Destination buffer for the bytes read.</param>
        /// <param name="cancellationToken">Token checked before or during the read.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Flush() => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="origin">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="value">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Throws a supplied server exception before or during multipart file reads.
    /// </summary>
    /// <param name="inner">Underlying multipart data.</param>
    /// <param name="error">HTTP exception propagated by the simulated request body.</param>
    /// <param name="duringFile">Whether to let the parser enter the file section before producing the failure.</param>
    private sealed class RejectedBody(Stream inner, BadHttpRequestException error, bool duringFile) : Stream
    {
        /// <summary>
        /// Whether the stream already made its initial header data available before failing.
        /// </summary>
        private bool _returnedHeaders;
        /// <summary>
        /// Injects the configured HTTP failure immediately or after returning the first body fragment.
        /// </summary>
        /// <param name="buffer">Destination buffer for the bytes read.</param>
        /// <param name="cancellationToken">Token checked before or during the read.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        /// <exception cref="BadHttpRequestException">When the configured failure point is reached.</exception>
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!duringFile || _returnedHeaders)
                throw error;
            _returnedHeaders = true;
            return inner.ReadAsync(buffer[..Math.Min(256, buffer.Length)], cancellationToken);
        }
        /// <summary>
        /// Gets a value indicating that the fixture accepts read operations.
        /// </summary>
        public override bool CanRead => true;
        /// <summary>
        /// Gets a value indicating that the fixture does not support seeking.
        /// </summary>
        public override bool CanSeek => false;
        /// <summary>
        /// Gets a value indicating that the fixture does not support writing.
        /// </summary>
        public override bool CanWrite => false;
        /// <summary>
        /// Gets the unsupported length of the fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream length is requested.</exception>
        public override long Length => throw new NotSupportedException();
        /// <summary>
        /// Gets or sets the unsupported position of the nonseekable fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream position is read or changed.</exception>
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Flush() => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="origin">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="value">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
