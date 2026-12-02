using StagedArtifact = scp.filestorage.Common.StagedFile;
using System.Text;

namespace SCP.StorageFSC.Tests;

public sealed class StagedFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-staging-tests", Guid.NewGuid().ToString("N"));
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("", "E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855", "00000000")]
    [InlineData("abc", "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", "C2412435")]
    [InlineData("123456789", "15E2B0D3C33891EBB0F1EF609EC419420C20E320CE94C65FBC8C3312448EB225", "2639F4CB")]
    public async Task SinglePass_KnownHashesMatchPersistedByteOrder(string text, string sha256, string crc32)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        using var source = new ObservedSource(bytes);
        var artifact = await StagedArtifact.CreateAsync(source, _root, 1000, bytes.Length, Token);
        try
        {
            Assert.Equal(sha256, artifact.Sha256);
            Assert.Equal(crc32, artifact.Crc32);
            Assert.Equal(bytes.Length, artifact.Size);
            Assert.Equal(bytes, artifact.Sample.ToArray());
            Assert.Equal(bytes, await File.ReadAllBytesAsync(artifact.TemporaryPath, Token));
            Assert.Equal(bytes.Length, source.BytesRead);
            Assert.False(source.Disposed);
            Assert.Equal(".stage", Path.GetExtension(artifact.TemporaryPath));
            Assert.Equal(Path.GetFullPath(_root), Path.GetDirectoryName(artifact.TemporaryPath));
        }
        finally { await artifact.DisposeAsync(); }
        Assert.Empty(Directory.GetFiles(_root));
    }

    [Fact]
    public async Task FragmentedNonSeekableSource_IsReadOnceAndOnlyFirst4096BytesAreSampled()
    {
        var bytes = Enumerable.Range(0, 700000).Select(index => (byte)(index % 251)).ToArray();
        using var source = new ObservedSource(bytes, fragment: 371);
        await using var artifact = await StagedArtifact.CreateAsync(source, _root, bytes.Length, bytes.Length, Token);
        Assert.Equal(bytes.Length, source.BytesRead);
        Assert.Equal(bytes[..4096], artifact.Sample.ToArray());
        Assert.InRange(source.MaximumRequested, 1, 256 * 1024);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(artifact.TemporaryPath, Token));
    }

    [Fact]
    public async Task TinyFragments_AreCoalescedIntoThePooledDiskBlockWithoutChangingHashesOrSample()
    {
        var bytes = Enumerable.Range(0, 256 * 1024 + 4097).Select(index => (byte)(index % 251)).ToArray();
        var reads = 0;
        long? lengthBeforeSecondRead = null;
        using var source = new ObservedSource(bytes, fragment: 113, afterRead: () =>
        {
            if (++reads == 2) lengthBeforeSecondRead = new FileInfo(Assert.Single(Directory.GetFiles(_root))).Length;
        });

        await using var artifact = await StagedArtifact.CreateAsync(source, _root, bytes.Length, bytes.Length, Token);

        Assert.Equal(0, lengthBeforeSecondRead);
        Assert.Equal(bytes.Length, source.BytesRead);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), artifact.Sha256);
        Assert.Equal(Convert.ToHexString(System.IO.Hashing.Crc32.Hash(bytes)), artifact.Crc32);
        Assert.Equal(bytes[..4096], artifact.Sample.ToArray());
        Assert.Equal(bytes, await File.ReadAllBytesAsync(artifact.TemporaryPath, Token));
    }

    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(2, 1, 1)]
    [InlineData(3, 4, 4)]
    public async Task ActualSizeOrExpectedLengthViolation_CleansPartialStaging(int actual, int maximum, int expected)
    {
        using var source = new ObservedSource(new byte[actual]);
        await Assert.ThrowsAsync<InvalidDataException>(() => StagedArtifact.CreateAsync(source, _root, maximum, expected, Token));
        AssertNoArtifacts();
        Assert.True(source.BytesRead <= maximum + 1);
    }

    [Fact]
    public async Task CancelledRead_CleansPartialFileAndPreservesCancellation()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var source = new ObservedSource(new byte[700000], afterRead: cancellation.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StagedArtifact.CreateAsync(source, _root, 1000000, null, cancellation.Token));
        AssertNoArtifacts();
    }

    [Fact]
    public async Task ExpectedLengthOverrun_StopsAtFirstExcessByte()
    {
        using var source = new ObservedSource(new byte[1024]);
        await Assert.ThrowsAsync<InvalidDataException>(() => StagedArtifact.CreateAsync(source, _root, 2000, 4, Token));
        Assert.Equal(5, source.BytesRead);
        AssertNoArtifacts();
    }

    [Fact]
    public async Task FailedRead_CleansPartialFileAndPreservesOriginalError()
    {
        using var source = new ObservedSource(new byte[700000], failAfterRead: true);
        var error = await Assert.ThrowsAsync<IOException>(() => StagedArtifact.CreateAsync(source, _root, 1000000, null, Token));
        Assert.Equal("Source failed.", error.Message);
        AssertNoArtifacts();
    }

    [Fact]
    public async Task PreCancelledRequest_CreatesNoDirectoryOrFile()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var source = new ObservedSource([1]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StagedArtifact.CreateAsync(source, _root, 1, 1, cancellation.Token));
        Assert.False(Directory.Exists(_root));
        Assert.Equal(0, source.BytesRead);
    }

    [Fact]
    public async Task Disposal_IsIdempotentAndDetachmentTransfersPathOwnership()
    {
        using var source = new ObservedSource([1]);
        var artifact = await StagedArtifact.CreateAsync(source, _root, 1, 1, Token);
        artifact.DetachPath();
        await artifact.DisposeAsync();
        await artifact.DisposeAsync();
        Assert.True(File.Exists(artifact.TemporaryPath));
        File.Delete(artifact.TemporaryPath);
    }

    [Fact]
    public async Task ConcurrentStaging_UsesUniqueContainedPaths()
    {
        var artifacts = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            using var source = new ObservedSource([1, 2, 3]);
            return await StagedArtifact.CreateAsync(source, _root, 3, 3, Token);
        }));
        Assert.Equal(10, artifacts.Select(artifact => artifact.TemporaryPath).Distinct().Count());
        foreach (var artifact in artifacts) await artifact.DisposeAsync();
        AssertNoArtifacts();
    }

    private void AssertNoArtifacts()
    {
        if (Directory.Exists(_root)) Assert.Empty(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private sealed class ObservedSource(byte[] bytes, int fragment = int.MaxValue, Action? afterRead = null, bool failAfterRead = false) : Stream
    {
        public int BytesRead, MaximumRequested;
        public bool Disposed;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException("The stager must count actual bytes.");
        public override long Position { get => throw new NotSupportedException("The stager must not rewind."); set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (failAfterRead && BytesRead > 0) throw new IOException("Source failed.");
            MaximumRequested = Math.Max(MaximumRequested, buffer.Length);
            var count = Math.Min(Math.Min(buffer.Length, fragment), bytes.Length - BytesRead);
            bytes.AsMemory(BytesRead, count).CopyTo(buffer);
            BytesRead += count;
            if (count > 0) afterRead?.Invoke();
            return ValueTask.FromResult(count);
        }
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use asynchronous reads.");
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

