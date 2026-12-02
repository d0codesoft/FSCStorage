// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using StagedArtifact = scp.filestorage.Common.StagedFile;
using System.Text;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises staging hashes and sampling, temporary file ownership, and cleanup on read failures.
/// </summary>
public sealed class StagedFileTests : IDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-staging-tests", Guid.NewGuid().ToString("N"));
    /// <summary>
    /// Gets the xUnit cancellation token for the current test case.
    /// </summary>
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Verifies that staging produces the known SHA-256 and CRC-32 encodings in one pass.
    /// </summary>
    /// <param name="text">Text encoded as the input stream.</param>
    /// <param name="sha256">Expected SHA-256 fingerprint.</param>
    /// <param name="crc32">Expected CRC-32 fingerprint in persisted byte order.</param>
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

    /// <summary>
    /// Verifies that a nonseekable stream can be staged without rewinding and that the sample is capped at the first 4096 bytes.
    /// </summary>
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

    /// <summary>
    /// Verifies that coalescing tiny reads into a disk write buffer preserves the staged file's fingerprints and initial sample.
    /// </summary>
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

    /// <summary>
    /// Verifies that an enforced size or expected-length mismatch removes the partial staged file.
    /// </summary>
    /// <param name="actual">Actual input length in bytes.</param>
    /// <param name="maximum">Maximum accepted length in bytes.</param>
    /// <param name="expected">Expected input length in bytes.</param>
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

    /// <summary>
    /// Verifies that cancellation during a source read removes the partial stage and propagates the cancellation.
    /// </summary>
    [Fact]
    public async Task CancelledRead_CleansPartialFileAndPreservesCancellation()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var source = new ObservedSource(new byte[700000], afterRead: cancellation.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StagedArtifact.CreateAsync(source, _root, 1000000, null, cancellation.Token));
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that staging stops after the first byte beyond the expected length.
    /// </summary>
    [Fact]
    public async Task ExpectedLengthOverrun_StopsAtFirstExcessByte()
    {
        using var source = new ObservedSource(new byte[1024]);
        await Assert.ThrowsAsync<InvalidDataException>(() => StagedArtifact.CreateAsync(source, _root, 2000, 4, Token));
        Assert.Equal(5, source.BytesRead);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that staging deletes partial output and propagates the original source exception.
    /// </summary>
    [Fact]
    public async Task FailedRead_CleansPartialFileAndPreservesOriginalError()
    {
        using var source = new ObservedSource(new byte[700000], failAfterRead: true);
        var error = await Assert.ThrowsAsync<IOException>(() => StagedArtifact.CreateAsync(source, _root, 1000000, null, Token));
        Assert.Equal("Source failed.", error.Message);
        AssertNoArtifacts();
    }

    /// <summary>
    /// Verifies that a request already canceled does not create staging resources.
    /// </summary>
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

    /// <summary>
    /// Verifies that repeated disposal is safe and that a detached path remains under the caller's ownership.
    /// </summary>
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

    /// <summary>
    /// Verifies that simultaneous staging operations create distinct paths within the staging directory.
    /// </summary>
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

    /// <summary>
    /// Asserts that the fixture's temporary directory contains no staged files.
    /// </summary>
    private void AssertNoArtifacts()
    {
        if (Directory.Exists(_root)) Assert.Empty(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
    }
    /// <summary>
    /// Removes the temporary directory and any content created by the test.
    /// </summary>
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    /// <summary>
    /// Produces fragmented input to exercise staging buffers, partial reads, and failure cleanup.
    /// </summary>
    /// <param name="bytes">Bytes available to read.</param>
    /// <param name="fragment">Maximum bytes returned by each read.</param>
    /// <param name="afterRead">Optional callback triggered after a successful read.</param>
    /// <param name="failAfterRead">Whether a read should fail after the first read.</param>
    private sealed class ObservedSource(byte[] bytes, int fragment = int.MaxValue, Action? afterRead = null, bool failAfterRead = false) : Stream
    {
        /// <summary>
        /// Bytes consumed from the source and the largest read request in bytes, respectively.
        /// </summary>
        public int BytesRead, MaximumRequested;
        /// <summary>
        /// Whether disposal has reached the source stream.
        /// </summary>
        public bool Disposed;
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
        public override long Length => throw new NotSupportedException("The stager must count actual bytes.");
        /// <summary>
        /// Gets or sets the unsupported position of the nonseekable fixture stream.
        /// </summary>
        /// <exception cref="NotSupportedException">Whenever the stream position is read or changed.</exception>
        public override long Position { get => throw new NotSupportedException("The stager must not rewind."); set => throw new NotSupportedException(); }
        /// <summary>
        /// Reads a bounded fragment, tracks the requested buffer size, and runs the optional callback for nonempty reads.
        /// </summary>
        /// <param name="buffer">Destination buffer for the bytes read.</param>
        /// <param name="cancellationToken">Token checked before or during the read.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        /// <exception cref="IOException">When a previous read succeeded and the test requests a subsequent read failure.</exception>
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
        /// <summary>
        /// Records that disposal reached the observed source and calls the base implementation.
        /// </summary>
        /// <param name="disposing">Whether to release managed stream resources.</param>
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        /// <summary>
        /// Rejects an operation this fixture intentionally leaves unsupported.
        /// </summary>
        /// <param name="buffer">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="offset">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <param name="count">Argument required by the interface. The fixture rejects the call before using it.</param>
        /// <returns>No value is returned because the operation throws.</returns>
        /// <exception cref="NotSupportedException">Whenever this unsupported operation is invoked.</exception>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Use asynchronous reads.");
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

