// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Services;
using System.Diagnostics.Metrics;

namespace SCP.StorageFSC.Services;

/// <summary>Summarizes the latest completed integrity check for monitoring.</summary>
/// <param name="CheckedUtc">UTC time of the check, or null if none has completed.</param>
/// <param name="IsConsistent">Whether the last check found no issues, or null before the first result.</param>
/// <param name="MissingFiles">Stored records with missing physical files.</param>
/// <param name="HashMismatches">Stored records with digest mismatches.</param>
/// <param name="SizeMismatches">Stored records with byte-length mismatches.</param>
/// <param name="ReferenceCountMismatches">Stored records with reference count discrepancies.</param>
/// <param name="OrphanFiles">Registered records without tenant file references.</param>
public sealed record StorageIntegritySnapshot(DateTime? CheckedUtc, bool? IsConsistent, int MissingFiles, int HashMismatches,
    int SizeMismatches, int ReferenceCountMismatches, int OrphanFiles);

/// <summary>Only completed consistency checks update this bounded cache. Polling never scans storage.</summary>
public sealed class StorageIntegrityState : IDisposable
{
    /// <summary>Published integrity summary, initially carrying no observation time or outcome.</summary>
    private StorageIntegritySnapshot _snapshot = new(null, null, 0, 0, 0, 0, 0);
    /// <summary>Meter exposing the current integrity check status and issue counts.</summary>
    private readonly Meter _meter = new("FSCStorage.Integrity", "1.0");
    /// <summary>Initializes the integrity cache and registers metrics backed by its current snapshot.</summary>
    public StorageIntegrityState()
    {
        _meter.CreateObservableGauge("fsc.storage.integrity.checked", () => Current.CheckedUtc.HasValue ? 1 : 0);
        _meter.CreateObservableGauge("fsc.storage.integrity.missing", () => Current.MissingFiles);
        _meter.CreateObservableGauge("fsc.storage.integrity.hash_mismatches", () => Current.HashMismatches);
        _meter.CreateObservableGauge("fsc.storage.integrity.size_mismatches", () => Current.SizeMismatches);
        _meter.CreateObservableGauge("fsc.storage.integrity.reference_count_mismatches", () => Current.ReferenceCountMismatches);
        _meter.CreateObservableGauge("fsc.storage.integrity.orphans", () => Current.OrphanFiles);
    }
    /// <summary>Gets the latest published integrity summary without scanning storage.</summary>
    public StorageIntegritySnapshot Current => Volatile.Read(ref _snapshot);
    /// <summary>Publishes the monitoring subset of a completed consistency check.</summary>
    /// <param name="result">Completed consistency report to publish.</param>
    internal void Update(FileStorageConsistencyCheckResult result)
    {
        Update(new StorageIntegritySnapshot(result.CheckedAtUtc, result.IsConsistent, result.MissingFiles, result.HashMismatches,
            result.SizeMismatches, result.ReferenceCountMismatches, result.OrphanFiles));
    }

    /// <summary>Atomically publishes a result unless the current snapshot is newer.</summary>
    /// <param name="next">Candidate integrity snapshot to publish.</param>
    internal void Update(StorageIntegritySnapshot next)
    {
        StorageIntegritySnapshot previous;
        do
        {
            previous = Current;
            if (previous.CheckedUtc.HasValue && (!next.CheckedUtc.HasValue || previous.CheckedUtc.Value > next.CheckedUtc.Value)) return;
        } while (!ReferenceEquals(Interlocked.CompareExchange(ref _snapshot, next, previous), previous));
    }
    /// <summary>Stops reporting integrity observations through the meter.</summary>
    public void Dispose() => _meter.Dispose();
}
