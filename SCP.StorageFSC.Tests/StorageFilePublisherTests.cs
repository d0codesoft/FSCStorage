// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using SCP.StorageFSC.Services;
using StagedArtifact = scp.filestorage.Common.StagedFile;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises atomic visibility and failure cleanup when publishing staged content on the same or another filesystem.
/// </summary>
public sealed class StorageFilePublisherTests : IDisposable
{
    /// <summary>
    /// Unique temporary directory containing files created by this test fixture.
    /// </summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-publisher-" + Guid.NewGuid().ToString("N"));
    /// <summary>
    /// Gets the directory holding the original staged files.
    /// </summary>
    private string SourceDirectory => Path.Combine(_root, "source");
    /// <summary>
    /// Gets the directory where objects should become visible after publication.
    /// </summary>
    private string DestinationDirectory => Path.Combine(_root, "destination");
    /// <summary>
    /// Gets the xUnit cancellation token for the current test case.
    /// </summary>
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    /// <summary>
    /// Maximum time to wait for the test cross-device copy and synchronization signals.
    /// </summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Creates the temporary directory used by publication tests.
    /// </summary>
    public StorageFilePublisherTests()
    {
        Directory.CreateDirectory(SourceDirectory);
        Directory.CreateDirectory(DestinationDirectory);
    }

    /// <summary>
    /// Verifies that a cross-device copy never exposes partial data at its final path before a rename.
    /// </summary>
    /// <param name="existingDestination">Whether the final path begins with an existing object.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CrossDeviceCopy_KeepsFinalAbsentOrOldUntilAtomicRename(bool existingDestination)
    {
        var payload = Payload();
        await using var staged = await StageAsync(payload);
        var destination = Path.Combine(DestinationDirectory, "content.bin");
        var original = "previous complete object"u8.ToArray();
        if (existingDestination) await File.WriteAllBytesAsync(destination, original, Token);
        var mover = new CrossDeviceMover();
        await using var source = new PausedCopySource(staged.TemporaryPath);
        var publishing = StorageFilePublisher.PublishAsync(staged, destination, Token, mover, _ => source);
        await source.Paused.Task.WaitAsync(Timeout, Token);
        try
        {
            Assert.Equal(existingDestination, File.Exists(destination));
            if (existingDestination) Assert.Equal(original, await File.ReadAllBytesAsync(destination, Token));
            var sibling = Assert.Single(Directory.GetFiles(DestinationDirectory, ".publish-*.tmp"));
            Assert.NotEqual(Path.GetFullPath(destination), Path.GetFullPath(sibling));
            Assert.InRange(new FileInfo(sibling).Length, 1, payload.Length - 1);
            Assert.True(File.Exists(staged.TemporaryPath));
        }
        finally
        {
            source.Resume.TrySetResult();
            await publishing;
        }

        Assert.Equal(payload, await File.ReadAllBytesAsync(destination, Token));
        Assert.Equal(2, mover.Calls);
        Assert.Empty(Directory.GetFiles(DestinationDirectory, ".publish-*.tmp"));
        Assert.True(File.Exists(staged.TemporaryPath));
        await staged.DisposeAsync();
        Assert.False(File.Exists(staged.TemporaryPath));
        Assert.True(File.Exists(destination));
    }

    /// <summary>
    /// Verifies that failed cross-device publication removes the private copy and leaves original and existing content intact.
    /// </summary>
    /// <param name="failure">Publication failure to inject during the move or copy.</param>
    [Theory]
    [InlineData("read")]
    [InlineData("cancel")]
    [InlineData("rename")]
    public async Task FailedCrossDevicePublication_DeletesPrivateSiblingAndPreservesOldObjectAndOriginalStage(string failure)
    {
        var payload = Payload();
        await using var staged = await StageAsync(payload);
        var destination = Path.Combine(DestinationDirectory, "content.bin");
        var original = "previous complete object"u8.ToArray();
        await File.WriteAllBytesAsync(destination, original, Token);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var mover = new CrossDeviceMover(failFinalMove: failure == "rename");
        await using var source = new PausedCopySource(staged.TemporaryPath) { FailAfterPause = failure == "read" };
        var publishing = StorageFilePublisher.PublishAsync(staged, destination, cancellation.Token, mover, _ => source);
        try
        {
            await source.Paused.Task.WaitAsync(Timeout, Token);
            Assert.Single(Directory.GetFiles(DestinationDirectory, ".publish-*.tmp"));
            Assert.Equal(original, await File.ReadAllBytesAsync(destination, Token));
            if (failure == "cancel") cancellation.Cancel();
            else source.Resume.TrySetResult();

            if (failure == "cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await publishing.WaitAsync(Timeout, Token));
            else await Assert.ThrowsAsync<IOException>(async () => await publishing.WaitAsync(Timeout, Token));
        }
        finally
        {
            cancellation.Cancel();
            source.Resume.TrySetResult();
            try { await publishing.WaitAsync(Timeout, Token); }
            catch { /* Preserve the original assertion and release the controlled source. */ }
        }

        Assert.Equal(original, await File.ReadAllBytesAsync(destination, Token));
        Assert.Empty(Directory.GetFiles(DestinationDirectory, ".publish-*.tmp"));
        Assert.True(File.Exists(staged.TemporaryPath));
        Assert.Equal(payload, await File.ReadAllBytesAsync(staged.TemporaryPath, Token));
        await staged.DisposeAsync();
        Assert.False(File.Exists(staged.TemporaryPath));
    }

    /// <summary>
    /// Verifies that same-volume publication finishes with a rename and does not open the source for copying.
    /// </summary>
    /// <param name="existingDestination">Whether publication replaces an existing destination.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameVolumeNativeRename_PublishesCompleteObjectWithoutOpeningCopySource(bool existingDestination)
    {
        var payload = Payload();
        await using var staged = await StageAsync(payload);
        var destination = Path.Combine(DestinationDirectory, "native.bin");
        if (existingDestination) await File.WriteAllTextAsync(destination, "old", Token);

        await StorageFilePublisher.PublishAsync(staged, destination, Token,
            sourceFactory: _ => throw new InvalidOperationException("The same-volume fast path must not copy."));

        Assert.False(File.Exists(staged.TemporaryPath));
        Assert.Equal(payload, await File.ReadAllBytesAsync(destination, Token));
        Assert.Empty(Directory.GetFiles(DestinationDirectory, ".publish-*.tmp"));
        await staged.DisposeAsync();
        Assert.True(File.Exists(destination));
    }

    /// <summary>
    /// Stages bytes in the temporary source directory for an atomic publication test.
    /// </summary>
    /// <param name="bytes">Content to stage.</param>
    /// <returns>Owned staged artifact that the caller must dispose.</returns>
    private async Task<StagedArtifact> StageAsync(byte[] bytes)
    {
        using var source = new MemoryStream(bytes, writable: false);
        return await StagedArtifact.CreateAsync(source, SourceDirectory, bytes.Length, bytes.Length, Token);
    }
    /// <summary>
    /// Builds repeatable multi-block content for copy and rename assertions.
    /// </summary>
    /// <returns>Byte array containing the test payload.</returns>
    private static byte[] Payload()
    {
        var bytes = new byte[256 * 1024 + 37];
        for (var index = 0; index < bytes.Length; index++) bytes[index] = (byte)(index % 251);
        return bytes;
    }
    /// <summary>
    /// Removes the temporary directory and any content created by the test.
    /// </summary>
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    /// <summary>
    /// Injects a cross-device move failure to force the copy path and optionally fails publication of the copied object.
    /// </summary>
    /// <param name="failFinalMove">Whether to fail the final rename after the copy.</param>
    private sealed class CrossDeviceMover(bool failFinalMove = false) : IAtomicFileMover
    {
        /// <summary>
        /// Number of atomic move attempts made by the publisher.
        /// </summary>
        public int Calls;
        /// <summary>
        /// Forces the first rename to fail and delegates later attempts unless final publication failure is enabled.
        /// </summary>
        /// <param name="source">Source path submitted for the rename.</param>
        /// <param name="destination">Destination path submitted for the rename.</param>
        /// <returns>True if a later native move succeeds, otherwise false.</returns>
        public bool TryMove(string source, string destination)
        {
            if (++Calls == 1) return false;
            if (failFinalMove) return false;
            return new NativeAtomicFileMover().TryMove(source, destination);
        }
    }

    /// <summary>
    /// Opens the original staged file and lets a test observe the publication path while copying is paused.
    /// </summary>
    /// <param name="path">Path to the staged source opened for reading.</param>
    private sealed class PausedCopySource(string path) : Stream
    {
        /// <summary>
        /// Open staged file owned by the pauseable copy stream.
        /// </summary>
        private readonly FileStream _source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        /// <summary>
        /// Number of read attempts used to pause at the second read.
        /// </summary>
        private int _reads;
        /// <summary>
        /// Gets the signal set once the copy reaches its second read.
        /// </summary>
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Gets the signal that lets the test release the paused copy.
        /// </summary>
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Whether to inject an I/O error after the test releases the paused copy.
        /// </summary>
        public bool FailAfterPause;
        /// <summary>
        /// Pauses on the second read, then reads at most 4096 bytes from the staged source once released.
        /// </summary>
        /// <param name="buffer">Destination buffer for the bytes read.</param>
        /// <param name="cancellationToken">Token checked before or during the read.</param>
        /// <returns>Number of bytes written to the buffer, or zero at end of stream.</returns>
        /// <exception cref="IOException">When the test requests a copy failure after the pause.</exception>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (++_reads == 2)
            {
                Paused.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
                if (FailAfterPause) throw new IOException("Injected copy-source failure.");
            }
            return await _source.ReadAsync(buffer[..Math.Min(buffer.Length, 4096)], cancellationToken);
        }
        /// <summary>
        /// Asynchronously releases the open source file.
        /// </summary>
        public override ValueTask DisposeAsync() => _source.DisposeAsync();
        /// <summary>
        /// Releases the source file during managed disposal and calls the base implementation.
        /// </summary>
        /// <param name="disposing">Whether to release managed stream resources.</param>
        protected override void Dispose(bool disposing) { if (disposing) _source.Dispose(); base.Dispose(disposing); }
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
