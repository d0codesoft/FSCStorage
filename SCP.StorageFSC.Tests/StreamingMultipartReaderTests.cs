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

public sealed class StreamingMultipartReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-multipart-parser", Guid.NewGuid().ToString("N"));
    private static readonly IReadOnlySet<string> AllowedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "category", "externalKey" };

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

    [Fact]
    public async Task ReadAsync_ClosingBoundarySplitAcrossSingleByteReadsValidates()
    {
        var request = Request(FileSection("hello"));
        request.Body = new FragmentedStream(request.Body);
        await using var result = await new StreamingMultipartReader(_root).ReadAsync(
            request, 1024, AllowedFields, TestContext.Current.CancellationToken);
        Assert.Equal(5, result.FileSize);
    }

    [Theory]
    [InlineData("binary--test-boundary--substring")]
    [InlineData("binary\n--test-boundary--substring")]
    public async Task ReadAsync_BoundarySubstringOutsideMimeDelimiterLineRemainsFileContent(string content)
    {
        await using var result = await new StreamingMultipartReader(_root).ReadAsync(
            Request(FileSection(content)), 1024, AllowedFields, TestContext.Current.CancellationToken);
        Assert.Equal(content, await System.IO.File.ReadAllTextAsync(result.TemporaryPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadAsync_OversizedBoundaryRejectsBeforeConsumption()
    {
        var request = Request(FileSection("hello"));
        request.ContentType = "multipart/form-data; boundary=" + new string('x', 129);
        await Assert.ThrowsAsync<StreamingMultipartException>(() => new StreamingMultipartReader(_root).ReadAsync(
            request, 1024, AllowedFields, TestContext.Current.CancellationToken));
        Assert.Equal(0, request.Body.Position);
    }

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

    private static string Field(string name, string value) => $"--test-boundary\r\nContent-Disposition: form-data; name=\"{name}\"\r\n\r\n{value}\r\n";
    private static string FileSection(string value, string fileName = "document.txt") =>
        $"--test-boundary\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{fileName}\"\r\nContent-Type: text/plain\r\n\r\n{value}\r\n";

    private static HttpRequest Request(string sections, bool finalBoundary = true, string epilogue = "")
    {
        var request = new DefaultHttpContext().Request;
        request.ContentType = "multipart/form-data; boundary=test-boundary";
        request.Body = new MemoryStream(Encoding.UTF8.GetBytes(sections + (finalBoundary ? "--test-boundary--\r\n" : "") + epilogue));
        return request;
    }

    private void AssertNoArtifacts()
    {
        if (Directory.Exists(_root))
            Assert.Empty(Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }

    private sealed class CancellingStream(Stream inner, CancellationTokenSource cancellation) : Stream
    {
        private int _reads;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_reads == 3)
                cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return await inner.ReadAsync(buffer[..Math.Min(buffer.Length, 1024)], cancellationToken);
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FragmentedStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class RejectedBody(Stream inner, BadHttpRequestException error, bool duringFile) : Stream
    {
        private bool _returnedHeaders;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!duringFile || _returnedHeaders)
                throw error;
            _returnedHeaders = true;
            return inner.ReadAsync(buffer[..Math.Min(256, buffer.Length)], cancellationToken);
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
