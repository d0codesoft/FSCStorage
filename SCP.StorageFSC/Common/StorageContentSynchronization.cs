// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Globalization;

namespace scp.filestorage.Common;

/// <summary>Bounded process-local exclusion between publishing and removing identical content.</summary>
internal static class StorageContentSynchronization
{
    /// <summary>
    /// Fixed semaphore stripes indexed from the first byte of the SHA-256 digest.
    /// </summary>
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    /// <summary>
    /// Acquires process-local exclusion for publishing or removing content with the specified digest.
    /// </summary>
    /// <param name="sha256">Hexadecimal SHA-256 digest used to select the semaphore stripe.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A disposable lease holding the acquired stripe.</returns>
    internal static async ValueTask<IDisposable> AcquireAsync(string sha256, CancellationToken cancellationToken)
    {
        var gate = Gates[byte.Parse(sha256.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) % Gates.Length];
        await gate.WaitAsync(cancellationToken);
        return new Lease(gate);
    }

    /// <summary>
    /// Holds one content semaphore stripe until it is released.
    /// </summary>
    /// <param name="gate">Semaphore already acquired for the content operation.</param>
    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        /// <summary>
        /// Held semaphore, or null after the lease has released it.
        /// </summary>
        private SemaphoreSlim? _gate = gate;
        /// <summary>
        /// Releases the held semaphore at most once.
        /// </summary>
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
