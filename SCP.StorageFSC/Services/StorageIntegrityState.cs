using scp.filestorage.Services;
using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Services;

public sealed record StorageIntegritySnapshot(DateTime? CheckedUtc, bool? IsConsistent, int MissingFiles, int HashMismatches,
    int SizeMismatches, int ReferenceCountMismatches, int OrphanFiles);

/// <summary>Only completed consistency checks update this bounded cache. Polling never scans storage.</summary>
public sealed class StorageIntegrityState : IDisposable
{
    private StorageIntegritySnapshot _snapshot = new(null, null, 0, 0, 0, 0, 0);
    private readonly Meter _meter = new("FSCStorage.Integrity", "1.0");
    public StorageIntegrityState()
    {
        _meter.CreateObservableGauge("fsc.storage.integrity.checked", () => Current.CheckedUtc.HasValue ? 1 : 0);
        _meter.CreateObservableGauge("fsc.storage.integrity.missing", () => Current.MissingFiles);
        _meter.CreateObservableGauge("fsc.storage.integrity.hash_mismatches", () => Current.HashMismatches);
        _meter.CreateObservableGauge("fsc.storage.integrity.size_mismatches", () => Current.SizeMismatches);
        _meter.CreateObservableGauge("fsc.storage.integrity.reference_count_mismatches", () => Current.ReferenceCountMismatches);
        _meter.CreateObservableGauge("fsc.storage.integrity.orphans", () => Current.OrphanFiles);
    }
    public StorageIntegritySnapshot Current => Volatile.Read(ref _snapshot);
    internal void Update(FileStorageConsistencyCheckResult result)
    {
        Update(new StorageIntegritySnapshot(result.CheckedAtUtc, result.IsConsistent, result.MissingFiles, result.HashMismatches,
            result.SizeMismatches, result.ReferenceCountMismatches, result.OrphanFiles));
    }

    internal void Update(StorageIntegritySnapshot next)
    {
        StorageIntegritySnapshot previous;
        do
        {
            previous = Current;
            if (previous.CheckedUtc.HasValue && (!next.CheckedUtc.HasValue || previous.CheckedUtc.Value > next.CheckedUtc.Value)) return;
        } while (!ReferenceEquals(Interlocked.CompareExchange(ref _snapshot, next, previous), previous));
    }
    public void Dispose() => _meter.Dispose();
}
