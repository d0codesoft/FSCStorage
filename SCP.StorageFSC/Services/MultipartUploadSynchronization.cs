// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

namespace SCP.StorageFSC.Services;

// Shared by request scopes and the background worker. A bounded stripe table avoids
// retaining an unbounded dictionary of client-controlled upload identifiers.
/// <summary>
/// Serializes requests and background work on each multipart upload using bounded process-local lock stripes.
/// </summary>
internal static class MultipartUploadSynchronization
{
    /// <summary>
    /// Fixed semaphore stripe table used so client upload identifiers cannot grow lock state indefinitely.
    /// </summary>
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 256).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    /// <summary>
    /// Acquires the semaphore stripe shared by operations on the specified upload.
    /// </summary>
    /// <param name="uploadId">Public upload identifier used to select the stripe.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A lease whose disposal releases the acquired semaphore.</returns>
    public static async Task<IDisposable> AcquireAsync(Guid uploadId, CancellationToken cancellationToken)
    {
        var gate = Gates[(uint)uploadId.GetHashCode() % (uint)Gates.Length];
        await gate.WaitAsync(cancellationToken);
        return new Lease(gate);
    }

    /// <summary>
    /// Owns the acquisition of a multipart semaphore stripe and must be disposed once.
    /// </summary>
    /// <param name="gate">Semaphore already acquired for the protected operation.</param>
    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        /// <summary>
        /// Releases the acquired multipart semaphore stripe.
        /// </summary>
        public void Dispose() => gate.Release();
    }
}
