// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.Common;
using scp.filestorage.Data.Models;
using scp.filestorage.Data.Repositories;
using SCP.StorageFSC.Data.Repositories;

namespace SCP.StorageFSC.Services;

/// <summary>Reports the observed outcome of the most recent recovery pass.</summary>
/// <param name="UpdatedUtc">UTC timestamp when the report was updated.</param>
/// <param name="ReclaimedFiles">Number of files reclaimed during the pass.</param>
/// <param name="ReclaimedBytes">Sum of reclaimed file lengths in bytes.</param>
/// <param name="Failures">Number of recovery failures reported by the pass.</param>
public sealed record StorageRecoverySnapshot(DateTime UpdatedUtc, long ReclaimedFiles, long ReclaimedBytes, int Failures);

/// <summary>Holds the latest storage recovery diagnostics for monitoring.</summary>
public sealed class StorageRecoveryState
{
    /// <summary>Volatile reference to the published recovery summary.</summary>
    private StorageRecoverySnapshot _snapshot = new(DateTime.UtcNow, 0, 0, 0);
    /// <summary>Gets the most recently published recovery summary.</summary>
    public StorageRecoverySnapshot Current => Volatile.Read(ref _snapshot);
    /// <summary>Atomically publishes a replacement recovery summary.</summary>
    /// <param name="snapshot">Latest recovery observations to expose.</param>
    internal void Update(StorageRecoverySnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);
}

/// <summary>Reclaims interrupted staging and aged unregistered publication without deleting active content.</summary>
/// <param name="storage">Repository supplying registered content and coordinating physical cleanup.</param>
/// <param name="sessions">Repository used to enumerate multipart sessions.</param>
/// <param name="parts">Repository supplying referenced multipart part files.</param>
/// <param name="expiration">Service that expires abandoned multipart uploads.</param>
/// <param name="paths">Configured temporary and data directories.</param>
/// <param name="state">Process-local cache of the latest recovery report.</param>
/// <param name="logger">Logger for reclamation results and recoverable failures.</param>
public sealed class StorageRecoveryService(IStorageCommitRepository storage, IMultipartUploadSessionRepository sessions,
    IMultipartUploadPartRepository parts, MultipartUploadExpirationService expiration, ApplicationPaths paths,
    StorageRecoveryState state, ILogger<StorageRecoveryService> logger)
{
    /// <summary>Minimum age before an unregistered content object is eligible for recovery.</summary>
    private static readonly TimeSpan PublicationGrace = TimeSpan.FromHours(24);

    /// <summary>Reclaims abandoned staging files and unused registered or aged unregistered objects, then publishes the recovery summary.</summary>
    /// <param name="startup">True to include staging cleanup that is safe only before startup workers begin.</param>
    /// <param name="cancellationToken">Token used to cancel scanning, lock waits, and repository operations.</param>
    /// <returns>Counts of reclaimed files, reclaimed bytes, and observed failures.</returns>
    public async Task<StorageRecoverySnapshot> RecoverAsync(bool startup, CancellationToken cancellationToken)
    {
        long reclaimedFiles = 0, reclaimedBytes = 0;
        var failures = 0;
        if (startup)
        {
            // Called before hosted workers/listeners start: none of these stages can be active.
            foreach (var folder in new[] { "http-staging", "staging" })
            {
                var directory = FileStoragePathBuilder.ResolveUnderRoot(paths.TempPath, folder);
                if (!Directory.Exists(directory)) continue;
                foreach (var file in Directory.EnumerateFiles(directory))
                    if (IsOwnedStageName(Path.GetFileName(file))) Reclaim(file, paths.TempPath);
            }
            if (Directory.Exists(paths.DataPath))
                foreach (var file in Directory.EnumerateFiles(paths.DataPath, ".tmp_*", SearchOption.TopDirectoryOnly))
                    if (Guid.TryParseExact(Path.GetFileName(file).AsSpan(5), "N", out _)) Reclaim(file, paths.DataPath);
            if (Directory.Exists(paths.TempPath))
                foreach (var file in Directory.EnumerateFiles(paths.TempPath, "*.merged", SearchOption.TopDirectoryOnly))
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) Reclaim(file, paths.TempPath);
            await ReclaimUnregisteredPartsAsync();
        }
        if (!await expiration.ExpireAsync(DateTime.UtcNow, cancellationToken)) failures++;
        var registered = await storage.GetAllStoredAsync(cancellationToken);
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var knownPaths = new HashSet<string>(comparison);
        foreach (var stored in registered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var fullPath = FileStoragePathBuilder.ResolveUnderRoot(paths.DataPath, stored.PhysicalPath);
                knownPaths.Add(fullPath);
                if (stored.ReferenceCount <= 0)
                {
                    var bytes = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0;
                    if (await StorageObjectRemoval.TryRemoveAsync(stored, storage, paths, logger, cancellationToken))
                    { reclaimedFiles++; reclaimedBytes += bytes; }
                    else if (File.Exists(fullPath)) failures++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            { failures++; logger.LogWarning(ex, "Registered storage cleanup requires another recovery pass."); }
        }
        var cutoffUtc = DateTime.UtcNow - PublicationGrace;
        if (Directory.Exists(paths.DataPath))
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (var file in Directory.EnumerateFiles(paths.DataPath, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (startup && IsPublicationSibling(Path.GetFileName(file)) && !knownPaths.Contains(Path.GetFullPath(file)))
                { Reclaim(file, paths.DataPath); continue; }
                if (knownPaths.Contains(Path.GetFullPath(file)) || File.GetLastWriteTimeUtc(file) > cutoffUtc || !TryGetManagedHash(file, out var sha256)) continue;
                using var gate = await StorageContentSynchronization.AcquireAsync(sha256!, cancellationToken);
                // A current publication may have committed after the initial catalog snapshot.
                var current = await storage.FindBySha256Async(sha256!, cancellationToken);
                if (current is not null && comparison.Equals(FileStoragePathBuilder.ResolveUnderRoot(paths.DataPath, current.PhysicalPath), Path.GetFullPath(file))) continue;
                Reclaim(file, paths.DataPath);
            }
        }
        var summary = new StorageRecoverySnapshot(DateTime.UtcNow, reclaimedFiles, reclaimedBytes, failures);
        state.Update(summary);
        logger.LogInformation("Storage recovery completed. Startup={Startup}, ReclaimedFiles={ReclaimedFiles}, ReclaimedBytes={ReclaimedBytes}, Failures={Failures}",
            startup, reclaimedFiles, reclaimedBytes, failures);
        return summary;

        void Reclaim(string path, string root)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var safe = FileStoragePathBuilder.ResolveUnderRoot(root, Path.GetRelativePath(root, path));
                if (!File.Exists(safe)) return;
                var bytes = new FileInfo(safe).Length;
                File.Delete(safe);
                StorageTransferMetrics.RecordReclaimed(bytes);
                reclaimedFiles++; reclaimedBytes += bytes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            { failures++; logger.LogWarning(ex, "An interrupted storage artifact could not be reclaimed."); }
        }

        async Task ReclaimUnregisteredPartsAsync()
        {
            foreach (var status in new[] { MultipartUploadStatus.Created, MultipartUploadStatus.Uploading, MultipartUploadStatus.Completing, MultipartUploadStatus.Failed })
                foreach (var candidate in await sessions.GetByStatusAsync(status, cancellationToken))
                {
                    using var sessionGate = await MultipartUploadSynchronization.AcquireAsync(candidate.UploadId, cancellationToken);
                    var directory = FileStoragePathBuilder.ResolveUnderRoot(paths.TempPath, Path.Combine(candidate.TenantId.ToString("N"), candidate.UploadId.ToString("N")));
                    if (!Directory.Exists(directory)) continue;
                    var referenced = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
                    try
                    {
                        foreach (var part in await parts.GetBySessionIdAsync(candidate.Id, cancellationToken))
                            referenced.Add(FileStoragePathBuilder.ResolveUnderRoot(directory, part.StorageKey, allowRooted: true));
                        foreach (var path in Directory.EnumerateFiles(directory, "part-*.bin"))
                            if (!referenced.Contains(Path.GetFullPath(path))) Reclaim(path, paths.TempPath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    { failures++; logger.LogWarning(ex, "Unregistered multipart versions await a safe recovery pass."); }
                }
        }
    }

    /// <summary>Checks whether a file name matches a staging artifact created by the application.</summary>
    /// <param name="name">Candidate base file name.</param>
    /// <returns>True for a supported staging extension with a compact GUID stem.</returns>
    private static bool IsOwnedStageName(string name) =>
        (name.EndsWith(".stage", StringComparison.Ordinal) || name.EndsWith(".upload", StringComparison.Ordinal)) &&
        Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _);

    /// <summary>Checks whether a file name matches a temporary publication sibling.</summary>
    /// <param name="name">Candidate base file name.</param>
    /// <returns>True for a publication sibling name containing a compact GUID.</returns>
    private static bool IsPublicationSibling(string name) => name.StartsWith(".publish-", StringComparison.Ordinal) &&
        name.EndsWith(".tmp", StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(9, name.Length - 13), "N", out _);

    /// <summary>Recognizes a content-addressed data path and extracts its SHA-256 name.</summary>
    /// <param name="file">Candidate path under the configured data root.</param>
    /// <param name="hash">Parsed hash prefix when the path matches the managed layout.</param>
    /// <returns>True when the file name and both directory prefixes match.</returns>
    private bool TryGetManagedHash(string file, out string? hash)
    {
        hash = null;
        var relative = Path.GetRelativePath(paths.DataPath, file).Replace('\\', '/').Split('/');
        if (relative.Length != 3 || relative[0].Length != 2 || relative[1].Length != 2 || relative[2].Length < 64) return false;
        var name = relative[2];
        if (name.Length > 64 && name[64] != '.' || !name.AsSpan(0, 64).ToString().All(Uri.IsHexDigit)) return false;
        hash = name[..64];
        return relative[0].Equals(hash[..2], StringComparison.OrdinalIgnoreCase) && relative[1].Equals(hash.Substring(2, 2), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Runs periodic recovery passes while storage cleanup is enabled.</summary>
/// <param name="scopes">Factory for scopes resolving the recovery service.</param>
/// <param name="options">Runtime cleanup settings controlling whether passes run.</param>
/// <param name="state">Recovery state updated when a pass fails.</param>
/// <param name="logger">Logger for periodic recovery failures.</param>
public sealed class StorageRecoveryBackgroundService(IServiceScopeFactory scopes, SystemSettingsRuntimeOptions options,
    StorageRecoveryState state, ILogger<StorageRecoveryBackgroundService> logger) : BackgroundService
{
    /// <summary>Waits for hourly ticks, then reclaims storage artifacts when cleanup is enabled.</summary>
    /// <param name="stoppingToken">Token that signals application shutdown.</param>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (!options.Cleanup.Enabled) continue;
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<StorageRecoveryService>().RecoverAsync(startup: false, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    state.Update(state.Current with { UpdatedUtc = DateTime.UtcNow, Failures = 1 });
                    logger.LogError(ex, "Storage recovery failed; diagnostics remain degraded until a successful recovery pass.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
