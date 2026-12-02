namespace SCP.StorageFSC.Services;

// Shared by request scopes and the background worker. A bounded stripe table avoids
// retaining an unbounded dictionary of client-controlled upload identifiers.
internal static class MultipartUploadSynchronization
{
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public static async Task<IDisposable> AcquireAsync(Guid uploadId, CancellationToken cancellationToken)
    {
        var gate = Gates[(uint)uploadId.GetHashCode() % (uint)Gates.Length];
        await gate.WaitAsync(cancellationToken);
        return new Lease(gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
