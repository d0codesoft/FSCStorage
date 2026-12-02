using System.Globalization;

namespace scp.filestorage.Common;

/// <summary>Bounded process-local exclusion between publishing and removing identical content.</summary>
internal static class StorageContentSynchronization
{
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    internal static async ValueTask<IDisposable> AcquireAsync(string sha256, CancellationToken cancellationToken)
    {
        var gate = Gates[byte.Parse(sha256.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) % Gates.Length];
        await gate.WaitAsync(cancellationToken);
        return new Lease(gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
