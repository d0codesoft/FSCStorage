using scp.filestorage.Common;
using SCP.StorageFSC.Services;
using StagedArtifact = scp.filestorage.Common.StagedFile;

namespace SCP.StorageFSC.Tests;

public sealed class StorageFilePublisherTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fsc-publisher-" + Guid.NewGuid().ToString("N"));
    private string SourceDirectory => Path.Combine(_root, "source");
    private string DestinationDirectory => Path.Combine(_root, "destination");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public StorageFilePublisherTests()
    {
        Directory.CreateDirectory(SourceDirectory);
        Directory.CreateDirectory(DestinationDirectory);
    }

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

    private async Task<StagedArtifact> StageAsync(byte[] bytes)
    {
        using var source = new MemoryStream(bytes, writable: false);
        return await StagedArtifact.CreateAsync(source, SourceDirectory, bytes.Length, bytes.Length, Token);
    }
    private static byte[] Payload()
    {
        var bytes = new byte[256 * 1024 + 37];
        for (var index = 0; index < bytes.Length; index++) bytes[index] = (byte)(index % 251);
        return bytes;
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private sealed class CrossDeviceMover(bool failFinalMove = false) : IAtomicFileMover
    {
        public int Calls;
        public bool TryMove(string source, string destination)
        {
            if (++Calls == 1) return false;
            if (failFinalMove) return false;
            return new NativeAtomicFileMover().TryMove(source, destination);
        }
    }

    private sealed class PausedCopySource(string path) : Stream
    {
        private readonly FileStream _source = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        private int _reads;
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool FailAfterPause;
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
        public override ValueTask DisposeAsync() => _source.DisposeAsync();
        protected override void Dispose(bool disposing) { if (disposing) _source.Dispose(); base.Dispose(disposing); }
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
